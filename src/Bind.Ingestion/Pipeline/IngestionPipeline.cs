using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Ai;
using Bind.Ingestion.Chunking;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Markdown;
using Bind.Ingestion.Metadata;
using Bind.Ingestion.Models;
using Bind.Ingestion.Text;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Pipeline;

/// <summary>End-to-end conversion: source file(s) → AI-friendly Markdown + YAML frontmatter (+ optional chunks).</summary>
public sealed class IngestionPipeline
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ExtractorSelector _selector;
    private readonly IChatModel _chat;
    private readonly IngestionOptions _options;
    private readonly ILogger _log;
    private readonly HeuristicMetadataEnricher _heuristic = new();
    private readonly AiMetadataEnricher _ai;
    private readonly HashSet<string> _usedOutputs = new(StringComparer.OrdinalIgnoreCase);

    public IngestionPipeline(ExtractorSelector selector, IChatModel chat, IngestionOptions options, ILogger log)
    {
        _selector = selector;
        _chat = chat;
        _options = options;
        _log = log;
        _ai = new AiMetadataEnricher(chat, options, log);
    }

    /// <summary>Ingest a single file or every supported file under a directory.</summary>
    public async Task<IReadOnlyList<IngestionResult>> IngestAsync(string inputPath, CancellationToken ct)
    {
        Directory.CreateDirectory(_options.OutputDirectory);
        var results = new List<IngestionResult>();

        if (Directory.Exists(inputPath))
        {
            foreach (var file in EnumerateInputs(inputPath))
            {
                ct.ThrowIfCancellationRequested();
                results.Add(await IngestFileAsync(file, ct));
            }
        }
        else if (File.Exists(inputPath))
        {
            results.Add(await IngestFileAsync(inputPath, ct));
        }
        else
        {
            results.Add(IngestionResult.Fail(inputPath, "path not found"));
        }

        return results;
    }

    private IEnumerable<string> EnumerateInputs(string dir)
    {
        var outputFull = Path.GetFullPath(_options.OutputDirectory);
        var search = _options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var include = new HashSet<string>(_options.IncludeExtensions, StringComparer.OrdinalIgnoreCase);

        return Directory.EnumerateFiles(dir, "*", search)
            .Where(f => include.Contains(Path.GetExtension(f)))
            .Where(f => !Path.GetFullPath(f).StartsWith(outputFull, StringComparison.OrdinalIgnoreCase))
            .Where(f => !Path.GetFileName(f).StartsWith('~') && !Path.GetFileName(f).StartsWith('.'))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IngestionResult> IngestFileAsync(string path, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var (extractor, reason) = _selector.Select(path);
        if (extractor is null)
        {
            _log.LogInformation("SKIP {File} — {Reason}", Path.GetFileName(path), reason);
            return IngestionResult.Skip(path, reason ?? "unsupported");
        }

        var slug = ResolveSlug(path);
        var outputPath = Path.Combine(_options.OutputDirectory, slug + ".md");

        if (!_options.Overwrite && File.Exists(outputPath))
        {
            _log.LogInformation("SKIP {File} — output exists (use overwrite)", Path.GetFileName(path));
            return IngestionResult.Skip(path, "output exists");
        }

        try
        {
            _log.LogInformation("→ {File}", Path.GetFileName(path));
            var doc = await extractor.ExtractAsync(path, _options, ct);

            var metadata = new DocumentMetadata();
            await _heuristic.EnrichAsync(doc, metadata, string.Empty, ct);

            var assetsRel = slug + "_assets";
            PersistMedia(doc, assetsRel);

            var body = MarkdownRenderer.Render(doc);

            if (_options.GenerateAiMetadata && _chat.IsAvailable)
                await _ai.EnrichAsync(doc, metadata, body, ct);

            var finalMarkdown = FrontmatterWriter.Compose(metadata, body);
            await File.WriteAllTextAsync(outputPath, finalMarkdown, ct);

            if (_options.WriteChunkSidecar)
                await WriteChunkSidecarAsync(outputPath, metadata, body, ct);

            sw.Stop();
            _log.LogInformation("✓ {File} → {Out} ({Ms} ms{Ocr}{Ai})",
                Path.GetFileName(path), Path.GetFileName(outputPath), sw.ElapsedMilliseconds,
                doc.UsedOcr ? ", ocr" : "", metadata.MetadataModel is not null ? ", ai" : "");

            return new IngestionResult
            {
                SourcePath = path,
                OutputPath = outputPath,
                Success = true,
                Metadata = metadata,
                Duration = sw.Elapsed,
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            _log.LogError("✗ {File} — {Message}", Path.GetFileName(path), ex.Message);
            _log.LogDebug(ex, "Ingestion exception");
            return new IngestionResult { SourcePath = path, Error = ex.Message, Duration = sw.Elapsed };
        }
    }

    /// <summary>Writes embedded images/media next to the output file and rewrites their references.</summary>
    private void PersistMedia(ExtractedDocument doc, string assetsRel)
    {
        if (!_options.ExtractImages) return;

        var assetsAbs = Path.Combine(_options.OutputDirectory, assetsRel);
        int imageIndex = 0;
        bool created = false;

        void EnsureDir()
        {
            if (!created) { Directory.CreateDirectory(assetsAbs); created = true; }
        }

        // 1. Image blocks carrying raw bytes (PDF).
        foreach (var block in doc.Blocks.Where(b => b.Kind == BlockKind.Image && b.ImageBytes is { Length: > 0 }))
        {
            EnsureDir();
            var ext = MimeToExt(block.ImageMimeType);
            var fileName = $"image-{++imageIndex:D3}{ext}";
            try
            {
                File.WriteAllBytes(Path.Combine(assetsAbs, fileName), block.ImageBytes!);
                block.ImagePath = $"{assetsRel}/{fileName}";
                block.ImageBytes = null; // free memory
            }
            catch (Exception ex) { _log.LogDebug(ex, "Failed writing image asset."); }
        }

        // 2. Inline media referenced from RawMarkdown blocks (Pandoc). Rewrite the reference strings.
        if (doc.InlineMedia.Count > 0)
        {
            var replacements = new Dictionary<string, string>();
            foreach (var (key, bytes) in doc.InlineMedia)
            {
                EnsureDir();
                var ext = Path.GetExtension(key);
                if (string.IsNullOrEmpty(ext)) ext = ".png";
                var fileName = $"media-{++imageIndex:D3}{ext}";
                try
                {
                    File.WriteAllBytes(Path.Combine(assetsAbs, fileName), bytes);
                    replacements[key] = $"{assetsRel}/{fileName}";
                }
                catch (Exception ex) { _log.LogDebug(ex, "Failed writing inline media."); }
            }

            if (replacements.Count > 0)
            {
                foreach (var block in doc.Blocks.Where(b => b.Kind == BlockKind.RawMarkdown))
                    foreach (var (oldRef, newRef) in replacements)
                        block.Text = block.Text.Replace(oldRef, newRef);
            }
        }
    }

    private async Task WriteChunkSidecarAsync(string outputPath, DocumentMetadata meta, string body, CancellationToken ct)
    {
        var chunks = MarkdownChunker.Chunk(body, _options.ChunkMaxChars, _options.ChunkOverlapChars);
        var sidecar = new
        {
            source = meta.SourcePath,
            title = meta.Title,
            language = meta.Language,
            document_type = meta.DocumentType,
            chunk_count = chunks.Count,
            chunks = chunks.Select(c => new { index = c.Index, char_count = c.CharCount, text = c.Text }),
        };
        var sidecarPath = Path.ChangeExtension(outputPath, ".chunks.json");
        await File.WriteAllTextAsync(sidecarPath, JsonSerializer.Serialize(sidecar, JsonOpts), ct);
    }

    private string ResolveSlug(string path)
    {
        var raw = Path.GetFileNameWithoutExtension(path);
        var baseName = _options.PreserveOriginalFileName
            ? (string.IsNullOrWhiteSpace(raw) ? "document" : raw.Trim())
            : TextUtils.Slugify(raw);
        var name = baseName;
        if (!_usedOutputs.Add(name))
        {
            name = $"{baseName}-{TextUtils.ShortHash(Path.GetFullPath(path))}";
            _usedOutputs.Add(name);
        }
        return name;
    }

    private static string MimeToExt(string? mime) => mime switch
    {
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tiff",
        _ => ".png",
    };
}
