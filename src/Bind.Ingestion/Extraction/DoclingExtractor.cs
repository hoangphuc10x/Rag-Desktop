using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Bind.Ingestion.Util;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Extraction;

/// <summary>
/// Extracts PDFs by invoking the local <c>docling</c> CLI, which produces high-quality Markdown
/// (layout, tables, figures). Emits a single <see cref="BlockKind.RawMarkdown"/> block and stages any
/// referenced images as inline media (so the pipeline writes them to <c>&lt;slug&gt;_assets/</c> and rewrites
/// the links). Falls back to the in-process <see cref="PdfExtractor"/> when Docling is unavailable or
/// fails and <see cref="DoclingOptions.FallbackToPdfPig"/> is set.
/// </summary>
public sealed class DoclingExtractor : IDocumentExtractor
{
    private static readonly Regex ImageRef = new(@"!\[[^\]]*\]\(([^)\s]+)", RegexOptions.Compiled);

    private readonly DoclingOptions _options;
    private readonly IDocumentExtractor _fallback;
    private readonly ILogger _log;
    private readonly Lazy<bool> _available;

    public DoclingExtractor(DoclingOptions options, IDocumentExtractor fallback, ILogger log)
    {
        _options = options;
        _fallback = fallback;
        _log = log;
        _available = new Lazy<bool>(() => ProcessRunner.IsOnPath(_options.Executable));
    }

    public string[] SupportedExtensions => new[] { ".pdf" };

    /// <summary>Whether the configured Docling executable is resolvable on PATH.</summary>
    public bool DoclingAvailable => _available.Value;

    public async Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        try
        {
            if (!DoclingAvailable)
                throw new InvalidOperationException(
                    $"docling CLI not found on PATH (looked for '{_options.Executable}'). Install it with: pipx install docling");
            return await ExtractViaDoclingAsync(path, options, ct);
        }
        catch (Exception ex) when (_options.FallbackToPdfPig && ex is not OperationCanceledException)
        {
            _log.LogWarning("Docling failed for {File} ({Msg}); falling back to PdfPig.",
                Path.GetFileName(path), ex.Message);
            return await _fallback.ExtractAsync(path, options, ct);
        }
    }

    private async Task<ExtractedDocument> ExtractViaDoclingAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = Path.GetFileName(path),
            Extension = ".pdf",
        };

        var outDir = Path.Combine(Path.GetTempPath(), $"bind-docling-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outDir);
        try
        {
            var args = new[]
            {
                path,
                "--to", "md",
                "--output", outDir,
                // "referenced" writes images to a sidecar folder; "placeholder" keeps text only.
                "--image-export-mode", options.ExtractImages ? "referenced" : "placeholder",
                options.EnableOcr ? "--ocr" : "--no-ocr",
            };

            var timeoutMs = Math.Max(30, _options.TimeoutSeconds) * 1000;
            var result = await ProcessRunner.RunAsync(_options.Executable, args, timeoutMs: timeoutMs, ct: ct);
            if (!result.Success)
                throw new InvalidOperationException($"docling exited {result.ExitCode}: {Tail(result.StdErr)}");

            var mdPath = FindMarkdown(outDir, path)
                ?? throw new InvalidOperationException("docling produced no .md output.");
            var markdown = (await File.ReadAllTextAsync(mdPath, ct)).Trim();
            if (markdown.Length == 0)
                throw new InvalidOperationException("docling produced empty Markdown.");

            if (options.ExtractImages)
                await LoadInlineMediaAsync(markdown, Path.GetDirectoryName(mdPath)!, doc, ct);

            doc.Blocks.Add(DocumentBlock.Raw(markdown));
        }
        finally
        {
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true); } catch { /* ignore */ }
        }

        return doc;
    }

    /// <summary>Locate the Markdown Docling wrote: prefer the file matching the source stem, else the largest .md.</summary>
    private static string? FindMarkdown(string outDir, string sourcePath)
    {
        var mds = Directory.EnumerateFiles(outDir, "*.md", SearchOption.AllDirectories).ToList();
        if (mds.Count == 0) return null;
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        return mds.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
            ?? mds.OrderByDescending(f => new FileInfo(f).Length).First();
    }

    /// <summary>Reads each image referenced by the Markdown into <see cref="ExtractedDocument.InlineMedia"/>,
    /// keyed by the exact reference string so the pipeline can rewrite it into the assets folder.</summary>
    private async Task LoadInlineMediaAsync(string markdown, string baseDir, ExtractedDocument doc, CancellationToken ct)
    {
        foreach (Match m in ImageRef.Matches(markdown))
        {
            var refPath = m.Groups[1].Value.Trim();
            if (refPath.Length == 0 || doc.InlineMedia.ContainsKey(refPath)) continue;
            // Skip embedded data URIs and remote references — only local sidecar files are staged.
            if (refPath.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            if (Uri.TryCreate(refPath, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") continue;

            var onDisk = Path.IsPathRooted(refPath) ? refPath : Path.Combine(baseDir, refPath);
            if (!File.Exists(onDisk)) continue;
            try { doc.InlineMedia[refPath] = await File.ReadAllBytesAsync(onDisk, ct); }
            catch (Exception ex) { _log.LogDebug(ex, "Failed reading docling image {Path}.", onDisk); }
        }
    }

    private static string Tail(string s, int max = 400)
    {
        s = s.Trim();
        return s.Length <= max ? s : "…" + s[^max..];
    }

    /// <summary>Whether the docling CLI is resolvable on PATH — used for the desktop status probe.</summary>
    public static bool IsInstalled(string executable = "docling") => ProcessRunner.IsOnPath(executable);
}
