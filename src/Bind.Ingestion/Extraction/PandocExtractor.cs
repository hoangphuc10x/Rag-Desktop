using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Bind.Ingestion.Util;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Extraction;

/// <summary>
/// Converts word-processor / markup formats to GitHub-Flavored Markdown via the Pandoc CLI,
/// extracting embedded media. Emits a single <see cref="BlockKind.RawMarkdown"/> block.
/// </summary>
public sealed class PandocExtractor : IDocumentExtractor
{
    private static readonly Regex ImageRef = new(@"!\[[^\]]*\]\(([^)]+)\)", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> FormatByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = "docx",
        [".rtf"] = "rtf",
        [".odt"] = "odt",
        [".epub"] = "epub",
        [".html"] = "html",
        [".htm"] = "html",
    };

    private readonly ILogger _log;
    private readonly Lazy<bool> _pandocAvailable = new(() => ProcessRunner.IsOnPath("pandoc"));

    public PandocExtractor(ILogger log) => _log = log;

    public string[] SupportedExtensions => new[] { ".docx", ".rtf", ".odt", ".epub", ".html", ".htm" };

    public bool PandocAvailable => _pandocAvailable.Value;

    public async Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = Path.GetFileName(path),
            Extension = ext,
        };

        if (!PandocAvailable)
            throw new InvalidOperationException("pandoc is not installed. Install it (e.g. `brew install pandoc`) to convert " + ext + " files.");

        var format = FormatByExtension.TryGetValue(ext, out var f) ? f : "markdown";
        var mediaDir = Path.Combine(Path.GetTempPath(), $"bind-pandoc-{Guid.NewGuid():N}");

        try
        {
            var args = new[]
            {
                path,
                "-f", format,
                "-t", "gfm",
                "--wrap=none",
                "--extract-media", mediaDir,
            };
            var result = await ProcessRunner.RunAsync("pandoc", args, timeoutMs: 120_000, ct: ct);
            if (!result.Success)
                throw new InvalidOperationException($"pandoc failed ({result.ExitCode}): {result.StdErr.Trim()}");

            var markdown = result.StdOut;

            if (options.ExtractImages)
                markdown = await LoadInlineMediaAsync(markdown, doc, ct);
            else
                markdown = ImageRef.Replace(markdown, m => $"![{ImageAltPlaceholder}]()"); // drop media refs

            doc.Blocks.Add(DocumentBlock.Raw(markdown.Trim()));
        }
        finally
        {
            try { if (Directory.Exists(mediaDir)) Directory.Delete(mediaDir, recursive: true); } catch { /* ignore */ }
        }

        return doc;
    }

    private const string ImageAltPlaceholder = "image";

    /// <summary>Reads each referenced media file into <see cref="ExtractedDocument.InlineMedia"/>, keyed by the
    /// exact path string that appears in the Markdown so the pipeline can rewrite it later.</summary>
    private async Task<string> LoadInlineMediaAsync(string markdown, ExtractedDocument doc, CancellationToken ct)
    {
        foreach (Match m in ImageRef.Matches(markdown))
        {
            var refPath = m.Groups[1].Value.Trim();
            if (refPath.Length == 0 || doc.InlineMedia.ContainsKey(refPath)) continue;

            var onDisk = ResolveMediaPath(refPath);
            if (onDisk is null || !File.Exists(onDisk)) continue;

            try
            {
                doc.InlineMedia[refPath] = await File.ReadAllBytesAsync(onDisk, ct);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Failed reading extracted media {Path}.", onDisk);
            }
        }
        return markdown;
    }

    private static string? ResolveMediaPath(string refPath)
    {
        // Pandoc emits absolute paths (from --extract-media). Handle file: URIs defensively too.
        if (refPath.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(refPath, UriKind.Absolute, out var uri))
            return uri.LocalPath;
        return refPath;
    }
}
