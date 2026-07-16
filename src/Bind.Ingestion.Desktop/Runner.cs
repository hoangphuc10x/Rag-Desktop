using System.Diagnostics;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Ai;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Models;
using Bind.Ingestion.Ocr;
using Bind.Ingestion.Pipeline;
using Bind.Rag;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Desktop;

/// <summary>Request payload from the UI for a conversion run.</summary>
public sealed class ConvertRequest
{
    public string? InputPath { get; set; }
    public string? OutputDir { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public bool Ai { get; set; } = true;
    public bool Ocr { get; set; } = true;
    public bool Chunks { get; set; } = false;
    /// <summary>Also index the converted documents into the Graph-RAG store.</summary>
    public bool Index { get; set; } = true;
}

public sealed record FileResultDto(
    string Source, string? Output, bool Success, bool Skipped,
    string? SkipReason, string? Error, DocumentMetadata? Metadata, string? Markdown);

public sealed record ConvertResponse(
    string OutputDir, string? Note, IReadOnlyList<FileResultDto> Results,
    int? IndexedChunks = null, int? IndexedEntities = null, int? IndexedRelations = null);

/// <summary>Builds and runs the ingestion pipeline for one request, mapping results to UI-friendly DTOs.</summary>
public static class Runner
{
    public static async Task<ConvertResponse> RunAsync(
        string inputPath,
        string outputDir,
        ConvertRequest req,
        AiOptions baseAi,
        IngestionOptions baseIngestion,
        DoclingOptions docling,
        RagOptions rag,
        RagStore? ragStore,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var log = loggerFactory.CreateLogger("bind");

        // The same imported PDF fans out into two INDEPENDENT flows (neither blocks the other):
        //   • Flow B (Docling → Markdown): converts the file and saves a readable .md into the project's
        //     docs/ folder (RAG-DESKTOP/docs/<original name>.md). Runs first, so the .md is persisted
        //     even if vectorising later fails.
        //   • Flow A (vectors for answering): embeds + builds the knowledge graph into the shared RAG
        //     store. Wrapped so an embedding/graph failure never affects the already-saved .md.
        var docsDir = ResolveProjectDocsDir(fallbackBase: outputDir);

        var options = new IngestionOptions
        {
            OutputDirectory = docsDir,
            PreserveOriginalFileName = true,
            Recursive = true,
            Overwrite = true,
            ExtractImages = baseIngestion.ExtractImages,
            EnableOcr = req.Ocr,
            OcrLanguages = baseIngestion.OcrLanguages,
            OcrMinCharsPerPage = baseIngestion.OcrMinCharsPerPage,
            GenerateAiMetadata = req.Ai,
            WriteChunkSidecar = req.Chunks,
            MaxAiInputChars = baseIngestion.MaxAiInputChars,
            MaxSpreadsheetRows = baseIngestion.MaxSpreadsheetRows,
        };

        var aiOptions = new AiOptions
        {
            Provider = string.IsNullOrWhiteSpace(req.Provider) ? baseAi.Provider : req.Provider!,
            Model = string.IsNullOrWhiteSpace(req.Model) ? baseAi.Model : req.Model!,
            ApiKey = baseAi.ApiKey,
            BaseUrl = baseAi.BaseUrl,
            MaxTokens = baseAi.MaxTokens,
            Temperature = baseAi.Temperature,
            TimeoutSeconds = baseAi.TimeoutSeconds,
        };

        IChatModel chat = options.GenerateAiMetadata ? ChatModelFactory.Create(aiOptions, log) : new NullChatModel();
        string? note = null;

        if (options.GenerateAiMetadata && chat.IsAvailable)
        {
            try
            {
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probe.CancelAfter(TimeSpan.FromSeconds(20));
                _ = await chat.CompleteAsync("Health check.", "Reply: ok", 8, probe.Token);
            }
            catch (Exception ex)
            {
                note = $"AI '{chat.Name}' is unreachable ({ex.Message}). Falling back to heuristic metadata.";
                log.LogWarning("{Note}", note);
                options.GenerateAiMetadata = false;
                chat = new NullChatModel();
            }
        }
        else if (options.GenerateAiMetadata && !chat.IsAvailable)
        {
            note = "AI not configured (missing key/endpoint). Falling back to heuristic metadata.";
            options.GenerateAiMetadata = false;
        }

        IOcrEngine ocr = options.EnableOcr ? new TesseractCliOcrEngine(log) : new NullOcrEngine();
        var selector = ExtractorSelector.CreateDefault(docling, ocr, log);

        // ===== FLOW B: Docling → Markdown (saved to RAG-DESKTOP/docs/) =====
        // PDFs go through the Docling CLI (with in-process PdfPig fallback if it's missing/fails), so this
        // flow still produces a .md even when Docling is unavailable.
        log.LogInformation("Flow B (Docling → Markdown): converting into {Docs}", docsDir);
        var pipeline = new IngestionPipeline(selector, chat, options, log);
        var results = await pipeline.IngestAsync(inputPath, ct);

        var dtos = new List<FileResultDto>(results.Count);
        foreach (var r in results)
        {
            string? markdown = null;
            if (r.Success && r.OutputPath is not null && File.Exists(r.OutputPath))
            {
                try { markdown = await File.ReadAllTextAsync(r.OutputPath, ct); } catch { /* ignore */ }
            }
            dtos.Add(new FileResultDto(
                Source: r.SourcePath,
                Output: r.OutputPath,
                Success: r.Success,
                Skipped: r.Skipped,
                SkipReason: r.SkipReason,
                Error: r.Error,
                Metadata: r.Metadata,
                Markdown: markdown));
        }

        // ===== FLOW A: vectors for answering (embeddings + graph → shared RAG store) =====
        // Independent of Flow B: it reuses the converted Markdown (best quality when Docling is installed,
        // PdfPig fallback otherwise), and every failure is caught so it can never undo the saved .md.
        int? indexedChunks = null, indexedEntities = null, indexedRelations = null;
        if (req.Index && ragStore is not null)
        {
            log.LogInformation("Flow A (vectors): indexing into RAG store {Db}", ragStore.DatabasePath);
            // `chat` is the (health-checked) model: real when reachable, Null otherwise → graph auto-disables.
            using var ragSvc = RagService.Create(rag, chat, baseAi.MaxTokens, ragStore, log);
            if (!ragSvc.EmbeddingsAvailable)
                note = Append(note, $"Embeddings ({rag.Embeddings.Model}) unavailable — run Ollama to index into RAG.");

            int c = 0, e = 0, rl = 0;
            foreach (var d in dtos.Where(d => d.Success && d.Markdown is not null && d.Metadata is not null))
            {
                try
                {
                    var res = await ragSvc.IndexAsync(d.Markdown!, d.Metadata!, ct);
                    c += res.Chunks; e += res.Entities; rl += res.Relations;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { log.LogWarning("Flow A index error {File}: {Msg}", Path.GetFileName(d.Source), ex.Message); }
            }
            indexedChunks = c; indexedEntities = e; indexedRelations = rl;
        }

        return new ConvertResponse(Path.GetFullPath(docsDir), note, dtos, indexedChunks, indexedEntities, indexedRelations);
    }

    private static string? Append(string? note, string extra) =>
        string.IsNullOrEmpty(note) ? extra : note + " " + extra;

    /// <summary>
    /// Resolves the project's <c>docs/</c> folder (RAG-DESKTOP/docs) by walking up from the app base
    /// directory to the folder that holds the solution file. Falls back to <c>&lt;fallbackBase&gt;/docs</c>
    /// when running outside the source tree (e.g. a published app).
    /// </summary>
    private static string ResolveProjectDocsDir(string fallbackBase)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Bind.Ingestion.sln")))
                return Path.Combine(dir.FullName, "docs");
        }
        return Path.Combine(fallbackBase, "docs");
    }
}
