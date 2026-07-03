using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Ai;
using Bind.Ingestion.Desktop;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Models;
using Bind.Ingestion.Util;
using Bind.Rag;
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
var baseMarker = app.Configuration.GetSection("Marker").Get<MarkerOptions>() ?? new MarkerOptions();
var baseRag = app.Configuration.GetSection("Rag").Get<RagOptions>() ?? new RagOptions();
var defaultOut = DefaultOutputDir();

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
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = await askChat.CompleteAsync("Health check.", "Reply: ok", 8, probe.Token);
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

app.UseDefaultFiles();
app.UseStaticFiles();

// ---- API ----
app.MapGet("/api/status", async () =>
{
    bool marker = baseMarker.Enabled && await MarkerPdfExtractor.PingAsync(baseMarker.BaseUrl, TimeSpan.FromSeconds(1));
    return Results.Ok(new
    {
        pandoc = ProcessRunner.IsOnPath("pandoc"),
        tesseract = ProcessRunner.IsOnPath("tesseract"),
        marker,
        markerEnabled = baseMarker.Enabled,
        provider = baseAi.Provider,
        model = baseAi.Model,
        baseUrl = baseAi.BaseUrl,
        defaultOutputDir = defaultOut,
        ocrLanguages = baseIngestion.OcrLanguages,
        embeddingsModel = baseRag.Embeddings.Model,
        embeddingsAvailable = ragForAsk.EmbeddingsAvailable,
        ragGraph = ragForAsk.GraphEnabled,
    });
});

app.MapPost("/api/convert", async (ConvertRequest req, ILoggerFactory lf, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.InputPath) ||
        (!File.Exists(req.InputPath) && !Directory.Exists(req.InputPath)))
        return Results.BadRequest(new { error = "Đường dẫn không tồn tại: " + req.InputPath });

    var outDir = string.IsNullOrWhiteSpace(req.OutputDir) ? defaultOut : req.OutputDir!;
    var response = await Runner.RunAsync(req.InputPath!, outDir, req, baseAi, baseIngestion, baseMarker, baseRag, ragStore, lf, ct);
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

    var response = await Runner.RunAsync(req.InputPath!, req.OutputDir!, req, baseAi, baseIngestion, baseMarker, baseRag, ragStore, lf, ct);
    return Results.Ok(response);
});

// ---- Graph-RAG query API ----
app.MapPost("/api/rag/ask", async (AskRequest r, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(r.Question))
        return Results.BadRequest(new { error = "Câu hỏi trống" });
    var answer = await ragForAsk.AskAsync(r.Question!, ct);
    return Results.Ok(answer);
});

app.MapGet("/api/rag/stats", () => Results.Ok(ragForAsk.Stats()));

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
