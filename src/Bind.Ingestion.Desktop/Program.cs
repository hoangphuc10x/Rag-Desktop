using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Ai;
using Bind.Ingestion.Desktop;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Markdown;
using Bind.Ingestion.Models;
using Bind.Ingestion.Util;
using Bind.Rag;
using Bind.Rag.Query;
using Bind.Rag.Store;
using Photino.NET;
using Velopack;

// Velopack must run before anything else: it handles the install / update / uninstall hooks and
// exits for those, then continues normally. It is a no-op for an ordinary launch and in dev runs.
VelopackApp.Build().Run();

// Pin content/web root to the app's own folder so it serves wwwroot regardless of the launch cwd.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

int port = FindFreePort();
var url = $"http://127.0.0.1:{port}/";
builder.WebHost.UseUrls(url);

var app = builder.Build();

// Base options from appsettings; per-request overrides come from the UI.
var baseIngestion = app.Configuration.GetSection("Ingestion").Get<IngestionOptions>() ?? new IngestionOptions();
var baseAi = app.Configuration.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
var baseDocling = app.Configuration.GetSection("Docling").Get<DoclingOptions>() ?? new DoclingOptions();
var baseRag = app.Configuration.GetSection("Rag").Get<RagOptions>() ?? new RagOptions();
var defaultOut = DefaultOutputDir();

// ---- user Setup overlay: the first-run screen persists the user's choice (Local Ollama vs Gemini
//      cloud) outside the read-only bundle; overlay it onto the base options before building services.
var userSettings = SettingsStore.Load();
bool configured = userSettings?.Configured == true;
if (userSettings is not null)
    SettingsStore.ApplyTo(userSettings, baseAi, baseRag);

// ---- shared Graph-RAG store + query service ----
var ragLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("rag");
var ragDbPath = string.IsNullOrWhiteSpace(baseRag.DatabasePath)
    ? Path.Combine(defaultOut, "rag.db") : baseRag.DatabasePath!;
var ragStore = new RagStore(ragDbPath, baseRag.Embeddings.Dimensions, baseRag.SqliteVecPath, ragLog);

// Chat used for answering + (via convert) graph extraction. Health-checked once at startup.
IChatModel askChat = ChatModelFactory.Create(baseAi, ragLog);
if (askChat.IsAvailable)
{
    try
    {
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        // Block instead of await: on macOS the Photino window below MUST be created on the process
        // main thread. A real await here (no SynchronizationContext in a console app) would resume
        // the rest of startup — including window creation — on a thread-pool thread, and AppKit
        // throws ("setting the main menu on a non-main thread") when that happens.
        askChat.CompleteAsync("Health check.", "Reply: ok", 8, probe.Token).GetAwaiter().GetResult();
        ragLog.LogInformation("RAG answering model {Model} reachable.", askChat.Name);
    }
    catch (OperationCanceledException)
    {
        // The probe timed out but the endpoint accepted the request: the model is almost certainly
        // still cold-loading (large local models take a while on first call). Keep it — the first
        // real answer just takes longer. Only a hard connection error (below) disables answering.
        ragLog.LogInformation("RAG answering model {Model} is loading; the first answer may be slow.", askChat.Name);
    }
    catch (Exception ex)
    {
        ragLog.LogWarning("RAG answering model '{Model}' not reachable ({Msg}); answers will be extractive until restart.",
            askChat.Name, ex.Message);
        askChat = new NullChatModel();
    }
}
var ragForAsk = RagService.Create(baseRag, askChat, baseAi.MaxTokens, ragStore, ragLog);

// Summarization + web-source lookup reuse the same answering model. Summaries read the structured
// Markdown in docs/ directly (headings preserved), so they don't depend on the vector index.
var summaryService = new SummaryService(askChat, baseAi.MaxTokens, ragLog);
var webSourceFinder = new WebSourceFinder(askChat, baseAi.MaxTokens, ragLog);
var docsDir = DocsLibrary.ResolveDocsDir(defaultOut);

app.UseDefaultFiles();
app.UseStaticFiles();

// ---- API ----
app.MapGet("/api/status", () =>
{
    bool docling = baseDocling.Enabled && DoclingExtractor.IsInstalled(baseDocling.Executable);
    return Results.Ok(new
    {
        pandoc = ProcessRunner.IsOnPath("pandoc"),
        tesseract = ProcessRunner.IsOnPath("tesseract"),
        docling,
        doclingEnabled = baseDocling.Enabled,
        provider = baseAi.Provider,
        model = baseAi.Model,
        baseUrl = baseAi.BaseUrl,
        defaultOutputDir = defaultOut,
        ocrLanguages = baseIngestion.OcrLanguages,
        embeddingsModel = baseRag.Embeddings.Model,
        embeddingsAvailable = ragForAsk.EmbeddingsAvailable,
        ragGraph = ragForAsk.GraphEnabled,
        configured,
        mode = userSettings?.Mode ?? "local",
    });
});

app.MapPost("/api/convert", async (ConvertRequest req, ILoggerFactory lf, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.InputPath) ||
        (!File.Exists(req.InputPath) && !Directory.Exists(req.InputPath)))
        return Results.BadRequest(new { error = "Path does not exist: " + req.InputPath });

    var outDir = string.IsNullOrWhiteSpace(req.OutputDir) ? defaultOut : req.OutputDir!;
    var response = await Runner.RunAsync(req.InputPath!, outDir, req, baseAi, baseIngestion, baseDocling, baseRag, ragStore, lf, ct);
    return Results.Ok(response);
});

app.MapPost("/api/upload", async (HttpRequest request, ILoggerFactory lf, CancellationToken ct) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data required" });
    var form = await request.ReadFormAsync(ct);
    if (form.Files.Count == 0) return Results.BadRequest(new { error = "No files provided" });

    var stamp = Guid.NewGuid().ToString("N")[..8];
    var tempIn = Path.Combine(Path.GetTempPath(), "bind-in-" + stamp);
    Directory.CreateDirectory(tempIn);
    var tempInFull = Path.GetFullPath(tempIn);
    foreach (var file in form.Files)
    {
        var dest = SafeDestination(tempInFull, file.FileName);
        if (dest is null) continue;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await using var fs = File.Create(dest);
        await file.CopyToAsync(fs, ct);
    }

    var requestedOut = NullIfEmpty(form["outputDir"]);
    var req = new ConvertRequest
    {
        InputPath = tempIn,
        OutputDir = requestedOut ?? Path.Combine(defaultOut, "upload-" + stamp),
        Provider = NullIfEmpty(form["provider"]),
        Model = NullIfEmpty(form["model"]),
        Ai = form["ai"] != "false",
        Ocr = form["ocr"] != "false",
        Chunks = form["chunks"] == "true",
    };

    var response = await Runner.RunAsync(req.InputPath!, req.OutputDir!, req, baseAi, baseIngestion, baseDocling, baseRag, ragStore, lf, ct);
    return Results.Ok(response);
});

// ---- Graph-RAG query API ----
app.MapPost("/api/rag/ask", async (AskRequest r, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(r.Question))
        return Results.BadRequest(new { error = "Empty question" });
    var answer = await ragForAsk.AskAsync(r.Question!, ct);
    return Results.Ok(answer);
});

app.MapGet("/api/rag/stats", () => Results.Ok(ragForAsk.Stats()));

// ---- documents + summarization ----
// List the ingested Markdown documents available to summarize.
app.MapGet("/api/docs", () => Results.Ok(DocsLibrary.List(docsDir)));

// Table of contents (ATX headings) of one document, so the UI can pick a chapter/section.
app.MapGet("/api/docs/outline", async (string path, CancellationToken ct) =>
{
    var full = DocsLibrary.SafePath(docsDir, path);
    if (full is null) return Results.BadRequest(new { error = "Không tìm thấy tài liệu." });
    var md = await File.ReadAllTextAsync(full, ct);
    return Results.Ok(MarkdownOutline.Parse(md));
});

// Summarize the whole document, or one section when headingId is provided.
app.MapPost("/api/summarize", async (SummarizeRequest r, CancellationToken ct) =>
{
    var full = DocsLibrary.SafePath(docsDir, r.Path);
    if (full is null) return Results.BadRequest(new { error = "Không tìm thấy tài liệu." });
    var md = await File.ReadAllTextAsync(full, ct);
    var result = await summaryService.SummarizeAsync(md, r.HeadingId, ct);
    return Results.Ok(result);
});

// Trace where a passage's information originates on the public web (Gemini Google Search grounding).
app.MapPost("/api/find-sources", async (FindSourcesRequest r, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(r.Text))
        return Results.BadRequest(new { error = "Chưa có nội dung." });
    var result = await webSourceFinder.FindAsync(r.Text!, ct);
    return Results.Ok(result);
});

// ---- self-update (Velopack + GitHub Releases) ----
app.MapGet("/api/update/check", async (CancellationToken ct) =>
{
    try { return Results.Ok(await Updater.CheckAsync(ct)); }
    catch (Exception ex) { return Results.Ok(new { installed = false, error = ex.Message }); }
});

app.MapPost("/api/update/apply", async (CancellationToken ct) =>
{
    try { return Results.Ok(await Updater.ApplyAsync(ct)); }
    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
});

// ---- first-run Setup: choose Local (Ollama) or Cloud (Gemini free); persisted outside the bundle ----
app.MapGet("/api/setup", () => Results.Ok(new
{
    configured,
    mode = userSettings?.Mode ?? "local",
    provider = baseAi.Provider,
    model = baseAi.Model,
    embeddingModel = baseRag.Embeddings.Model,
}));

app.MapPost("/api/setup", (SetupRequest r) =>
{
    var mode = (r.Mode ?? "local").Trim().ToLowerInvariant();
    if (mode == "cloud" && string.IsNullOrWhiteSpace(r.ApiKey))
        return Results.BadRequest(new { error = "Cloud mode requires an API key." });

    var prev = SettingsStore.Load();
    var next = SettingsStore.FromRequest(mode, r.Provider, r.Model, r.ApiKey);
    SettingsStore.Save(next);

    // A different embedding shape makes existing vectors incompatible — wipe so the next run re-indexes cleanly.
    bool storeReset = SettingsStore.EmbeddingsDiffer(prev, next);
    if (storeReset)
    {
        try { ragForAsk.Reset(); }
        catch (Exception ex) { ragLog.LogWarning("Setup store reset failed: {Msg}", ex.Message); }
    }

    return Results.Ok(new { ok = true, restartRequired = true, storeReset });
});

// Ollama probe for the Local setup card: is the CLI installed, is the server up, which models are present.
app.MapGet("/api/setup/ollama", async (CancellationToken ct) =>
{
    bool installed = ProcessRunner.IsOnPath("ollama");
    var models = new List<string>();
    bool serverUp = false;
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        using var resp = await http.GetAsync("http://localhost:11434/api/tags", ct);
        if (resp.IsSuccessStatusCode)
        {
            serverUp = true;
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            if (json.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var m in arr.EnumerateArray())
                    if (m.TryGetProperty("name", out var n) && n.GetString() is { } name) models.Add(name);
        }
    }
    catch { /* server down — reported as serverUp=false */ }

    string[] needed = { "qwen2.5:3b", "bge-m3" };
    bool Has(string want) => models.Any(m => m == want || m == want + ":latest" || m.StartsWith(want + ":"));
    var missing = needed.Where(n => !Has(n)).ToArray();

    return Results.Ok(new { installed, serverUp, models, needed, missing });
});

// SSE stream of `ollama pull <model>` progress (proxied), consumed by an EventSource in the UI.
app.MapGet("/api/setup/ollama/pull", async (HttpContext ctx, string model, CancellationToken ct) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    var body = new StringContent(JsonSerializer.Serialize(new { name = model, stream = true }), Encoding.UTF8, "application/json");
    try
    {
        using var resp = await http.PostAsync("http://localhost:11434/api/pull", body, ct);
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
        {
            if (line.Length == 0) continue;
            await ctx.Response.WriteAsync($"data: {line}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
        }
        await ctx.Response.WriteAsync("event: done\ndata: {}\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
    catch (Exception ex)
    {
        await ctx.Response.WriteAsync($"event: error\ndata: {JsonSerializer.Serialize(new { error = ex.Message })}\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
});

app.MapPost("/api/rag/reset", () =>
{
    ragForAsk.Reset();
    return Results.Ok(ragForAsk.Stats());
});

// Open a converted file's folder in the OS file manager.
app.MapPost("/api/reveal", (RevealRequest r) =>
{
    try
    {
        var target = r.Path;
        if (string.IsNullOrWhiteSpace(target) || !Path.Exists(target)) return Results.BadRequest(new { error = "not found" });
        var dir = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
        if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", $"\"{dir}\"");
        else if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer", $"\"{dir}\"");
        else System.Diagnostics.Process.Start("xdg-open", $"\"{dir}\"");
        return Results.Ok(new { ok = true });
    }
    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
});

app.MapFallbackToFile("index.html");

app.Start();
Console.WriteLine($"BIND desktop backend listening on {url}");

// Headless / browser mode for servers and testing.
if (args.Contains("--server"))
{
    Console.WriteLine("Server-only mode. Open the URL above in a browser. Ctrl+C to stop.");
    app.WaitForShutdown();
    return;
}

try
{
    var window = new PhotinoWindow()
        .SetTitle("BIND — Ingestion")
        .SetUseOsDefaultSize(false)
        .SetSize(1280, 860)
        .Center()
        .Load(new Uri(url));

    window.WaitForClose();
}
catch (Exception ex)
{
    Console.WriteLine($"[!] Could not open the native window ({ex.Message}).");
    Console.WriteLine($"    Open it manually in a browser: {url}");
    app.WaitForShutdown();
    return;
}

await app.StopAsync();
return;

static int FindFreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int p = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return p;
}

static string DefaultOutputDir()
{
    var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    if (string.IsNullOrWhiteSpace(docs)) docs = Environment.CurrentDirectory;
    return Path.Combine(docs, "BIND-output");
}

static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

// Resolve an uploaded (possibly nested) file name to a safe path inside the temp folder.
static string? SafeDestination(string rootFull, string rawName)
{
    if (string.IsNullOrWhiteSpace(rawName)) return null;
    var parts = rawName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Where(p => p != "." && p != "..").ToArray();
    if (parts.Length == 0) return null;
    var dest = Path.GetFullPath(Path.Combine(rootFull, Path.Combine(parts)));
    // Reject anything that escapes the root.
    return dest.StartsWith(rootFull, StringComparison.Ordinal) ? dest : null;
}

record RevealRequest(string Path);
record AskRequest(string? Question);
record SetupRequest(string? Mode, string? Provider, string? Model, string? ApiKey);
record SummarizeRequest(string? Path, int? HeadingId);
record FindSourcesRequest(string? Text);
