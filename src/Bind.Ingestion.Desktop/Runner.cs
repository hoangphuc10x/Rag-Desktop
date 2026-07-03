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
        MarkerOptions marker,
        RagOptions rag,
        RagStore? ragStore,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var log = loggerFactory.CreateLogger("bind");

        var options = new IngestionOptions
        {
            OutputDirectory = outputDir,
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
                note = $"AI '{chat.Name}' không kết nối được ({ex.Message}). Dùng metadata heuristic.";
                log.LogWarning("{Note}", note);
                options.GenerateAiMetadata = false;
                chat = new NullChatModel();
            }
        }
        else if (options.GenerateAiMetadata && !chat.IsAvailable)
        {
            note = "Chưa cấu hình AI (thiếu key/endpoint). Dùng metadata heuristic.";
            options.GenerateAiMetadata = false;
        }

        IOcrEngine ocr = options.EnableOcr ? new TesseractCliOcrEngine(log) : new NullOcrEngine();
        var selector = ExtractorSelector.CreateDefault(marker, ocr, log);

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

        // ---- index into the shared Graph-RAG store ----
        int? indexedChunks = null, indexedEntities = null, indexedRelations = null;
        if (req.Index && ragStore is not null)
        {
            // `chat` is the (health-checked) model: real when reachable, Null otherwise → graph auto-disables.
            using var ragSvc = RagService.Create(rag, chat, baseAi.MaxTokens, ragStore, log);
            if (!ragSvc.EmbeddingsAvailable)
                note = Append(note, $"Embeddings ({rag.Embeddings.Model}) không khả dụng — chạy Ollama để lập chỉ mục RAG.");

            int c = 0, e = 0, rl = 0;
            foreach (var d in dtos.Where(d => d.Success && d.Markdown is not null && d.Metadata is not null))
            {
                try
                {
                    var res = await ragSvc.IndexAsync(d.Markdown!, d.Metadata!, ct);
                    c += res.Chunks; e += res.Entities; rl += res.Relations;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { log.LogWarning("Index lỗi {File}: {Msg}", Path.GetFileName(d.Source), ex.Message); }
            }
            indexedChunks = c; indexedEntities = e; indexedRelations = rl;
        }

        return new ConvertResponse(Path.GetFullPath(outputDir), note, dtos, indexedChunks, indexedEntities, indexedRelations);
    }

    private static string? Append(string? note, string extra) =>
        string.IsNullOrEmpty(note) ? extra : note + " " + extra;
}
