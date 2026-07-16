using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Ai;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Models;
using Bind.Ingestion.Ocr;
using Bind.Ingestion.Pipeline;
using Bind.Ingestion.Util;
using Bind.Rag;
using Bind.Rag.Query;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;

const string Usage = """
BIND Ingestion — convert PDF/Word/Excel/… into AI-friendly Markdown, and query them with Graph-RAG.

Usage:
  bind-ingest <input> [options]        Convert file/dir → Markdown and index into the Graph-RAG store.
  bind-ingest ask "<question>" [options] Ask a question over the indexed corpus.

  <input>              A file or a directory to convert.

Options:
  -o, --out <dir>      Output directory (default: ./out or appsettings).
  --provider <name>    AI provider: local | openai | anthropic | gemini | none.
  --model <id>         Model id (e.g. qwen3:8b, claude-opus-4-8, gpt-4o-mini, gemini-2.0-flash).
  --base-url <url>     Base URL for a local OpenAI-compatible server (default Ollama).
  --no-ai              Skip AI metadata; use heuristics only.
  --ocr / --no-ocr     Enable/disable OCR fallback for scanned PDFs (default: enabled).
  --overwrite          Re-convert and overwrite existing outputs (default on).
  --no-overwrite       Skip files whose output already exists.
  --no-recursive       Do not recurse into sub-directories.
  --chunks             Also emit a .chunks.json sidecar (RAG-ready).

  RAG:
  --no-index           Convert only; do not index into the Graph-RAG store.
  --no-graph           Index vectors only; skip LLM entity/relation extraction.
  --db <path>          Graph-RAG SQLite file (default: <out>/rag.db).
  --top-k <n>          Chunks retrieved for 'ask' (default: 12).

  -v, --verbose        Debug logging.
  -h, --help           Show this help.

API keys are read from env vars when not in appsettings:
  ANTHROPIC_API_KEY, OPENAI_API_KEY, GEMINI_API_KEY.
""";

// ---- parse args ----
var argsList = args.ToList();
if (argsList.Count == 0 || argsList.Contains("-h") || argsList.Contains("--help"))
{
    Console.WriteLine(Usage);
    return argsList.Count == 0 ? 1 : 0;
}

bool verbose = argsList.Remove("-v") | argsList.Remove("--verbose");

// ---- logging ----
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Is(verbose ? LogEventLevel.Debug : LogEventLevel.Information)
    .WriteTo.Console(outputTemplate: "[{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();
using var loggerFactory = new SerilogLoggerFactory(Log.Logger);
var log = loggerFactory.CreateLogger("bind");

// ---- configuration ----
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables(prefix: "BIND_")
    .Build();

var ingestion = config.GetSection("Ingestion").Get<IngestionOptions>() ?? new IngestionOptions();
var ai = config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
var docling = config.GetSection("Docling").Get<DoclingOptions>() ?? new DoclingOptions();
var rag = config.GetSection("Rag").Get<RagOptions>() ?? new RagOptions();

// 'ask' verb: everything after it (that isn't a flag) is the question.
bool askMode = argsList.Count > 0 && string.Equals(argsList[0], "ask", StringComparison.OrdinalIgnoreCase);
if (askMode) argsList.RemoveAt(0);

// ---- apply CLI overrides ----
string? inputPath = null;
bool doIndex = true;
var questionParts = new List<string>();
for (int i = 0; i < argsList.Count; i++)
{
    var a = argsList[i];
    switch (a)
    {
        case "-o" or "--out": ingestion.OutputDirectory = Next(argsList, ref i); break;
        case "--provider": ai.Provider = Next(argsList, ref i); break;
        case "--model": ai.Model = Next(argsList, ref i); break;
        case "--base-url": ai.BaseUrl = Next(argsList, ref i); break;
        case "--no-ai": ingestion.GenerateAiMetadata = false; break;
        case "--ocr": ingestion.EnableOcr = true; break;
        case "--no-ocr": ingestion.EnableOcr = false; break;
        case "--overwrite": ingestion.Overwrite = true; break;
        case "--no-overwrite": ingestion.Overwrite = false; break;
        case "--no-recursive": ingestion.Recursive = false; break;
        case "--chunks": ingestion.WriteChunkSidecar = true; break;
        case "--no-index": doIndex = false; break;
        case "--no-graph": rag.BuildGraph = false; break;
        case "--db": rag.DatabasePath = Next(argsList, ref i); break;
        case "--top-k": rag.Graph.TopKChunks = int.TryParse(Next(argsList, ref i), out var tk) ? tk : rag.Graph.TopKChunks; break;
        default:
            if (a.StartsWith('-')) { log.LogError("Unknown option: {Opt}", a); return 2; }
            if (askMode) questionParts.Add(a); else inputPath ??= a;
            break;
    }
}

var defaultDbPath = Path.Combine(Path.GetFullPath(ingestion.OutputDirectory), "rag.db");

if (!askMode && inputPath is null) { log.LogError("No input file or directory given. Use --help."); return 2; }
if (!askMode) inputPath = Path.GetFullPath(inputPath!);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); log.LogWarning("Cancelling…"); };

// ---- ask verb: query the Graph-RAG store ----
if (askMode)
{
    var question = string.Join(' ', questionParts).Trim();
    if (question.Length == 0) { log.LogError("A question is required. Example: bind-ingest ask \"your question\""); return 2; }

    IChatModel askChat = ChatModelFactory.Create(ai, log);
    using var ragAsk = RagService.Create(rag, askChat, ai.MaxTokens, defaultDbPath, log);
    var st = ragAsk.Stats();
    log.LogInformation("RAG: {Docs} documents · {Chunks} chunks · {Entities} entities · {Rel} relations ({Db})",
        st.Documents, st.Chunks, st.Entities, st.Relations, st.DatabasePath);
    if (!ragAsk.EmbeddingsAvailable)
        log.LogWarning("Embeddings unavailable — need Ollama + model '{Model}'.", rag.Embeddings.Model);

    RagAnswer answer;
    try { answer = await ragAsk.AskAsync(question, cts.Token); }
    catch (OperationCanceledException) { log.LogWarning("Cancelled."); return 130; }

    Console.WriteLine();
    Console.WriteLine(answer.Answer);
    if (answer.Citations.Count > 0)
    {
        Console.WriteLine("\nSources:");
        foreach (var c in answer.Citations)
        {
            var src = c.DocTitle ?? (c.SourcePath is null ? "?" : Path.GetFileName(c.SourcePath));
            Console.WriteLine($"  [{c.Index}] {src}{(c.Page is int p ? $", p.{p}" : "")}");
        }
    }
    if (answer.Note is not null) log.LogInformation("({Note})", answer.Note);
    Log.CloseAndFlush();
    return 0;
}

// ---- environment report ----
log.LogInformation("Input: {Input}", inputPath);
log.LogInformation("Output: {Output}", Path.GetFullPath(ingestion.OutputDirectory));
log.LogInformation("Pandoc: {P} | Tesseract OCR: {O} (langs {L})",
    ProcessRunner.IsOnPath("pandoc") ? "available" : "MISSING",
    ingestion.EnableOcr ? (ProcessRunner.IsOnPath("tesseract") ? "available" : "MISSING") : "off",
    ingestion.OcrLanguages);

// ---- AI model ----
IOcrEngine ocr = ingestion.EnableOcr ? new TesseractCliOcrEngine(log) : new NullOcrEngine();
IChatModel chat = ingestion.GenerateAiMetadata ? ChatModelFactory.Create(ai, log) : new NullChatModel();
bool chatReachable = false;

// ---- pre-flight AI health check (so we don't warn per-file) ----
if (ingestion.GenerateAiMetadata && chat.IsAvailable)
{
    try
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        probeCts.CancelAfter(TimeSpan.FromSeconds(20));
        _ = await chat.CompleteAsync("You are a health check.", "Reply with: ok", 8, probeCts.Token);
        log.LogInformation("AI: {Model} reachable.", chat.Name);
        chatReachable = true;
    }
    catch (Exception ex)
    {
        log.LogWarning("AI provider '{Model}' not reachable ({Msg}). Continuing with heuristic metadata only.",
            chat.Name, ex.Message);
        ingestion.GenerateAiMetadata = false;
    }
}
else if (ingestion.GenerateAiMetadata && !chat.IsAvailable)
{
    log.LogInformation("AI metadata disabled (no provider/key). Using heuristics only.");
    ingestion.GenerateAiMetadata = false;
}

// ---- run ----
if (docling.Enabled)
    log.LogInformation("PDF: Docling CLI '{Exe}' ({State}, fallback PdfPig: {Fb})",
        docling.Executable,
        DoclingExtractor.IsInstalled(docling.Executable) ? "available" : "MISSING",
        docling.FallbackToPdfPig);
var selector = ExtractorSelector.CreateDefault(docling, ocr, log);

var pipeline = new IngestionPipeline(selector, chat, ingestion, log);

IReadOnlyList<IngestionResult> results;
try
{
    results = await pipeline.IngestAsync(inputPath!, cts.Token);
}
catch (OperationCanceledException)
{
    log.LogWarning("Cancelled by user.");
    return 130;
}

// ---- summary ----
int ok = results.Count(r => r.Success);
int skipped = results.Count(r => r.Skipped);
int failed = results.Count(r => !r.Success && !r.Skipped);

log.LogInformation("Done. {Ok} converted, {Skip} skipped, {Fail} failed → {Out}",
    ok, skipped, failed, Path.GetFullPath(ingestion.OutputDirectory));

foreach (var r in results.Where(r => !r.Success && !r.Skipped))
    log.LogError("  failed: {File} — {Err}", Path.GetFileName(r.SourcePath), r.Error);

// ---- index into the Graph-RAG store ----
if (doIndex && ok > 0)
{
    IChatModel ragChat = chatReachable ? chat : new NullChatModel();
    using var ragSvc = RagService.Create(rag, ragChat, ai.MaxTokens, defaultDbPath, log);
    if (!ragSvc.EmbeddingsAvailable)
        log.LogWarning("Embeddings unavailable ({Model}) — graph built but vectors missing; 'ask' will be limited.", rag.Embeddings.Model);
    else if (!ragSvc.GraphEnabled)
        log.LogInformation("Vector-only indexing (graph disabled or AI unavailable).");

    foreach (var r in results.Where(r => r.Success && r.OutputPath is not null && r.Metadata is not null))
    {
        try
        {
            var mdText = await File.ReadAllTextAsync(r.OutputPath!, cts.Token);
            await ragSvc.IndexAsync(mdText, r.Metadata!, cts.Token);
        }
        catch (OperationCanceledException) { break; }
        catch (Exception ex) { log.LogWarning("Index error {File}: {Msg}", Path.GetFileName(r.SourcePath), ex.Message); }
    }

    var s = ragSvc.Stats();
    log.LogInformation("RAG store: {Docs} documents · {Chunks} chunks · {Entities} entities · {Rel} relations → {Db}",
        s.Documents, s.Chunks, s.Entities, s.Relations, s.DatabasePath);
}

Log.CloseAndFlush();
return failed > 0 ? 1 : 0;

static string Next(List<string> args, ref int i)
{
    if (i + 1 >= args.Count) throw new ArgumentException($"Missing value after {args[i]}");
    return args[++i];
}
