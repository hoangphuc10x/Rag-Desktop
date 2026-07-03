using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Bind.Ingestion.Text;

namespace Bind.Ingestion.Metadata;

/// <summary>Fills metadata from the file itself and cheap heuristics (no AI). Always runs first.</summary>
public sealed class HeuristicMetadataEnricher : IMetadataEnricher
{
    public Task EnrichAsync(ExtractedDocument doc, DocumentMetadata metadata, string markdownPreview, CancellationToken ct)
    {
        metadata.SourcePath = doc.SourcePath;
        metadata.SourceFileName = doc.SourceFileName;
        metadata.IngestedAt = DateTimeOffset.UtcNow;
        metadata.PageCount = doc.PageCount;
        metadata.OcrUsed = doc.UsedOcr;

        try
        {
            var fi = new FileInfo(doc.SourcePath);
            if (fi.Exists)
            {
                metadata.SourceBytes = fi.Length;
                metadata.SourceModified = fi.LastWriteTimeUtc;
                metadata.SourceSha256 = TextUtils.Sha256File(doc.SourcePath);
            }
        }
        catch { /* non-fatal */ }

        var plain = doc.PlainText();
        metadata.WordCount = TextUtils.WordCount(plain);
        metadata.Language = TextUtils.DetectLanguage(plain);

        if (doc.SourceProperties.TryGetValue("author", out var author) && !string.IsNullOrWhiteSpace(author))
            metadata.Author = author;

        if (doc.SourceProperties.TryGetValue("keywords", out var kw) && !string.IsNullOrWhiteSpace(kw))
            metadata.Keywords = kw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                  .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        metadata.Title = GuessTitle(doc);
        metadata.DocumentType = GuessDocumentType(doc.Extension);

        return Task.CompletedTask;
    }

    private static string GuessTitle(ExtractedDocument doc)
    {
        if (doc.SourceProperties.TryGetValue("title", out var t) && !string.IsNullOrWhiteSpace(t))
            return t.Trim();

        var heading = doc.Blocks.FirstOrDefault(b => b.Kind == BlockKind.Heading && !string.IsNullOrWhiteSpace(b.Text));
        if (heading is not null) return heading.Text.Trim();

        // Fall back to a readable form of the file name.
        var name = Path.GetFileNameWithoutExtension(doc.SourceFileName);
        name = name.Replace('_', ' ').Replace('-', ' ').Trim();
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ");
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
    }

    private static string GuessDocumentType(string ext) => ext switch
    {
        ".pdf" => "pdf",
        ".docx" or ".rtf" or ".odt" => "word-document",
        ".xlsx" => "spreadsheet",
        ".csv" => "tabular-data",
        ".md" or ".markdown" => "markdown",
        ".html" or ".htm" => "web-page",
        ".epub" => "ebook",
        _ => "text",
    };
}
