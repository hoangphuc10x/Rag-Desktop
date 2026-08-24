using System.Net;
using System.Net.Sockets;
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
using Bind.Rag.Embeddings;
using Bind.Rag.Query;
using Bind.Rag.Store;
using Photino.NET;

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
// The "docs library" (what /api/docs lists, and Summarize/preview read from) IS the default save
// location — otherwise a convert/upload using the default "Lưu kết quả vào" path would silently land
// somewhere DocsLibrary never scans, and the Sources panel would show "chưa có tài liệu nào" forever.
var docsDir = DocsLibrary.ResolveDocsDir(DefaultOutputDir());
var defaultOut = docsDir;

// ---- user Settings overlay: the Settings panel persists the user's choice (Local Ollama vs Gemini
//      free-tier cloud key) outside the read-only bundle; overlay it onto the base options before
//      building services below.
var userSettings = SettingsStore.Load();
if (userSettings is not null)
    SettingsStore.ApplyTo(userSettings, baseAi, baseRag);

// ---- shared RAG store + query service ----
var ragLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("rag");
var ragDbPath = string.IsNullOrWhiteSpace(baseRag.DatabasePath)
    ? Path.Combine(defaultOut, "rag.db") : baseRag.DatabasePath!;
var ragStore = new RagStore(ragDbPath, baseRag.Embeddings.Dimensions, baseRag.SqliteVecPath, ragLog);

// Polled by the UI (GET /api/progress) so embedding a chunk batch shows a live % instead of the
// composer/dropzone just sitting on "Đang xử lý…" until the whole request succeeds or fails.
var embedProgress = new IngestProgress();

// Chat used for answering. Health-checked once at startup.
IChatModel askChat = ChatModelFactory.Create(baseAi, ragLog);
if (askChat.IsAvailable)
{
    try
    {
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Blocking (not await): top-level statements have no SynchronizationContext, so an
        // await here would resume on a ThreadPool thread — and the PhotinoWindow created
        // later must be created on this same (macOS main) thread, or AppKit crashes with
        // "setting the main menu on a non-main thread".
        _ = askChat.CompleteAsync("Health check.", "Reply: ok", 8, probe.Token).GetAwaiter().GetResult();
        ragLog.LogInformation("RAG answering model {Model} reachable.", askChat.Name);
    }
    catch (Exception ex)
    {
        ragLog.LogWarning("RAG answering model '{Model}' not reachable ({Msg}); answers will be extractive until restart.",
            askChat.Name, ex.Message);
        askChat = new NullChatModel();
    }
}
var ragForAsk = RagService.Create(baseRag, askChat, baseAi.MaxTokens, ragStore, ragLog);

// Summarization reuses the same answering model. Summaries read the structured Markdown in docs/
// directly (headings preserved), so they don't depend on the vector index.
var summaryService = new SummaryService(askChat, baseAi.MaxTokens, ragLog);

// Web-source lookup needs a grounded (web-search-capable) model — only Gemini supports that today.
// If the main chat model already IS a grounded Gemini client (Cloud mode), reuse it as-is. Otherwise,
// when Local mode is chosen for chat/embeddings, a separate Gemini key (UserSettings.GroundingApiKey)
// can be configured to run Gemini *alongside* Local just for this one feature — so switching to Cloud
// mode (and giving up the offline/private chat model) isn't required just to get web-grounded sources.
IChatModel groundingChat = askChat;
if (askChat is not IGroundedChatModel { IsAvailable: true } && !string.IsNullOrWhiteSpace(userSettings?.GroundingApiKey))
{
    groundingChat = new GeminiChatModel(userSettings.GroundingApiKey!, SettingsStore.GeminiChatModelDefault, baseAi.Temperature, baseAi.TimeoutSeconds);
    ragLog.LogInformation("Web grounding: dedicated Gemini key configured (main chat stays {Model}).", askChat.Name);
}
var webSourceFinder = new WebSourceFinder(groundingChat, baseAi.MaxTokens, ragLog);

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
        mode = userSettings?.Mode ?? "local",
    });
});

// Live progress for the ingest currently running — the UI polls this while an upload/convert request
// is in flight, since embedding can take a while and would otherwise show nothing until the whole
// request finishes (see IngestProgress).
app.MapGet("/api/progress", () =>
{
    var (active, stage, done, total) = embedProgress.Snapshot();
    int pct = total > 0 ? (int)Math.Round(done * 100.0 / total) : 0;
    return Results.Ok(new { active, stage, done, total, pct });
});

// ---- Settings: choose Local (Ollama) or Cloud (Gemini free-tier key); persisted outside the bundle.
// Takes effect after restart — the chat/embedding clients below are built once at startup.
app.MapGet("/api/setup", () => Results.Ok(new
{
    mode = userSettings?.Mode ?? "local",
    chatModel = userSettings?.Mode == "cloud" ? userSettings.ChatModel : baseAi.Model,
    hasApiKey = !string.IsNullOrWhiteSpace(userSettings?.ApiKey),
    hasGroundingKey = !string.IsNullOrWhiteSpace(userSettings?.GroundingApiKey),
}));

app.MapPost("/api/setup", (SetupRequest r) =>
{
    var mode = (r.Mode ?? "local").Trim().ToLowerInvariant();
    // Blank ApiKey is only an error the first time — once a key is saved, a blank field on a later
    // save (e.g. just switching the chat model) means "keep the existing key", not "clear it".
    if (mode == "cloud" && string.IsNullOrWhiteSpace(r.ApiKey) && string.IsNullOrWhiteSpace(userSettings?.ApiKey))
        return Results.BadRequest(new { error = "Chế độ Cloud cần một API key của Gemini." });

    var prev = userSettings;
    var next = SettingsStore.FromRequest(mode, r.ChatModel, r.ApiKey, prev);

    // Grounding key is independent of Mode: blank keeps the existing one, ClearGroundingKey removes it.
    next.GroundingApiKey = r.ClearGroundingKey == true
        ? null
        : string.IsNullOrWhiteSpace(r.GroundingApiKey) ? prev?.GroundingApiKey : r.GroundingApiKey!.Trim();

    SettingsStore.Save(next);
    userSettings = next;

    // A different embedding shape makes existing vectors incompatible — wipe so the next run re-indexes cleanly.
    bool storeReset = SettingsStore.EmbeddingsDiffer(prev, next);
    if (storeReset)
    {
        try { ragForAsk.Reset(); }
        catch (Exception ex) { ragLog.LogWarning("Setup store reset failed: {Msg}", ex.Message); }
    }

    return Results.Ok(new { ok = true, restartRequired = true, storeReset });
});

// Verifies a Gemini API key actually works before the user saves it — a cheap single completion call.
// Accepts an explicit key (testing before save) or, when omitted, re-tests whichever key is already
// saved for "main" (Cloud mode) or "grounding" (the parallel web-source key). Never echoes the key back.
app.MapPost("/api/setup/test-gemini", async (TestGeminiRequest r, CancellationToken ct) =>
{
    var key = !string.IsNullOrWhiteSpace(r.ApiKey) ? r.ApiKey!.Trim()
        : r.Which == "grounding" ? userSettings?.GroundingApiKey
        : userSettings?.ApiKey;
    if (string.IsNullOrWhiteSpace(key))
        return Results.Ok(new { ok = false, error = "Chưa có API key để kiểm tra." });

    var model = string.IsNullOrWhiteSpace(r.Model) ? SettingsStore.GeminiChatModelDefault : r.Model!.Trim();
    var candidate = new GeminiChatModel(key, model, 0.2, 20);
    try
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(TimeSpan.FromSeconds(15));
        await candidate.CompleteAsync("Health check.", "Reply: ok", 8, probe.Token);
        return Results.Ok(new { ok = true, model = candidate.Name });
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
        return Results.Ok(new { ok = false, error = "Hết thời gian chờ phản hồi từ Gemini." });
    }
    catch (Exception ex)
    {
        return Results.Ok(new { ok = false, error = ex.Message });
    }
});

app.MapPost("/api/convert", async (ConvertRequest req, ILoggerFactory lf, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.InputPath) ||
        (!File.Exists(req.InputPath) && !Directory.Exists(req.InputPath)))
        return Results.BadRequest(new { error = "Đường dẫn không tồn tại: " + req.InputPath });

    var outDir = string.IsNullOrWhiteSpace(req.OutputDir) ? defaultOut : req.OutputDir!;
    var response = await Runner.RunAsync(req.InputPath!, outDir, req, baseAi, baseIngestion, baseDocling, baseRag, ragStore, lf, ct, embedProgress);
    return Results.Ok(response);
});

app.MapPost("/api/upload", async (HttpRequest request, ILoggerFactory lf, CancellationToken ct) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Cần multipart/form-data" });
    var form = await request.ReadFormAsync(ct);
    if (form.Files.Count == 0) return Results.BadRequest(new { error = "Không có tệp nào" });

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

    var response = await Runner.RunAsync(req.InputPath!, req.OutputDir!, req, baseAi, baseIngestion, baseDocling, baseRag, ragStore, lf, ct, embedProgress);
    return Results.Ok(response);
});

// ---- RAG query API ----
app.MapPost("/api/rag/ask", async (AskRequest r, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(r.Question))
        return Results.BadRequest(new { error = "Câu hỏi trống" });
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

// Raw Markdown of one previously-ingested document, so the Sources panel can preview it again
// (the freshly-converted markdown is otherwise only available in the one-off /api/convert response).
app.MapGet("/api/docs/content", async (string path, CancellationToken ct) =>
{
    var full = DocsLibrary.SafePath(docsDir, path);
    if (full is null) return Results.BadRequest(new { error = "Không tìm thấy tài liệu." });
    var md = await File.ReadAllTextAsync(full, ct);
    return Results.Ok(new { path, markdown = md });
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

// Summarize arbitrary text the user pasted into chat (no ingested document involved) — the chat
// composer routes here when it detects a "summarize this" intent on a pasted passage.
app.MapPost("/api/summarize-text", async (SummarizeTextRequest r, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(r.Text))
        return Results.BadRequest(new { error = "Chưa có nội dung." });
    var result = await summaryService.SummarizeAsync(r.Text!, null, ct);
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
    Console.WriteLine($"[!] Không mở được cửa sổ native ({ex.Message}).");
    Console.WriteLine($"    Mở thủ công trong trình duyệt: {url}");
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
record SummarizeRequest(string? Path, int? HeadingId);
record SummarizeTextRequest(string? Text);
record FindSourcesRequest(string? Text);
record SetupRequest(string? Mode, string? ApiKey, string? ChatModel, string? GroundingApiKey, bool? ClearGroundingKey);
record TestGeminiRequest(string? ApiKey, string? Model, string? Which);
