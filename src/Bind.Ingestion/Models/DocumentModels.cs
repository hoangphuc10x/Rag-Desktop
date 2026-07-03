using System;
using System.Collections.Generic;
using System.Linq;

namespace Bind.Ingestion.Models;

/// <summary>Kinds of content blocks produced by extractors and consumed by the Markdown renderer.</summary>
public enum BlockKind
{
    Heading,
    Paragraph,
    Table,
    List,
    Code,
    Image,
    Quote,
    PageBreak,
    /// <summary>Text that is already valid Markdown (e.g. produced by Pandoc) and should be emitted verbatim.</summary>
    RawMarkdown,
}

/// <summary>A single unit of extracted content. Extractors emit these in reading order.</summary>
public sealed class DocumentBlock
{
    public BlockKind Kind { get; set; }
    public string Text { get; set; } = string.Empty;

    /// <summary>Heading level (1-6). Only meaningful for <see cref="BlockKind.Heading"/>.</summary>
    public int Level { get; set; } = 1;

    /// <summary>1-based source page number, when known (PDF).</summary>
    public int? PageNumber { get; set; }

    /// <summary>Table rows; first row is treated as the header. Only for <see cref="BlockKind.Table"/>.</summary>
    public List<List<string>>? TableRows { get; set; }

    /// <summary>List items. Only for <see cref="BlockKind.List"/>.</summary>
    public List<string>? ListItems { get; set; }

    // --- image blocks ---
    public byte[]? ImageBytes { get; set; }
    public string? ImageMimeType { get; set; }
    /// <summary>Alt text for the image (often the OCR text of the region).</summary>
    public string? ImageAlt { get; set; }
    /// <summary>Optional AI/vision caption.</summary>
    public string? ImageCaption { get; set; }
    /// <summary>Relative path assigned by the pipeline once the image is written to the assets folder.</summary>
    public string? ImagePath { get; set; }

    public static DocumentBlock Para(string text, int? page = null) =>
        new() { Kind = BlockKind.Paragraph, Text = text, PageNumber = page };

    public static DocumentBlock Head(string text, int level) =>
        new() { Kind = BlockKind.Heading, Text = text, Level = Math.Clamp(level, 1, 6) };

    public static DocumentBlock Raw(string markdown) =>
        new() { Kind = BlockKind.RawMarkdown, Text = markdown };
}

/// <summary>The raw result of extracting a source document, before Markdown rendering.</summary>
public sealed class ExtractedDocument
{
    public required string SourcePath { get; init; }
    public required string SourceFileName { get; init; }
    public required string Extension { get; init; }

    public List<DocumentBlock> Blocks { get; } = new();

    /// <summary>Media referenced inline from <see cref="BlockKind.RawMarkdown"/> blocks, keyed by the exact
    /// reference string used in the Markdown (e.g. a Pandoc <c>--extract-media</c> path).</summary>
    public Dictionary<string, byte[]> InlineMedia { get; } = new();

    /// <summary>Document properties read directly from the source file (author, title, etc.).</summary>
    public Dictionary<string, string?> SourceProperties { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int? PageCount { get; set; }
    public bool UsedOcr { get; set; }

    /// <summary>Concatenated plain text of all textual blocks — used for language detection and AI input.</summary>
    public string PlainText()
    {
        var parts = new List<string>();
        foreach (var b in Blocks)
        {
            switch (b.Kind)
            {
                case BlockKind.Heading:
                case BlockKind.Paragraph:
                case BlockKind.Quote:
                case BlockKind.RawMarkdown:
                    if (!string.IsNullOrWhiteSpace(b.Text)) parts.Add(b.Text);
                    break;
                case BlockKind.List:
                    if (b.ListItems is { Count: > 0 }) parts.Add(string.Join("\n", b.ListItems));
                    break;
                case BlockKind.Table:
                    if (b.TableRows is { Count: > 0 })
                        parts.Add(string.Join("\n", b.TableRows.Select(r => string.Join(" | ", r))));
                    break;
            }
        }
        return string.Join("\n\n", parts);
    }
}

/// <summary>Metadata attached to a converted document. Serialized to the Markdown YAML frontmatter.</summary>
public sealed class DocumentMetadata
{
    public string? Title { get; set; }
    public string? Summary { get; set; }
    public List<string> Tags { get; set; } = new();
    public List<string> Keywords { get; set; } = new();
    public List<string> Entities { get; set; } = new();
    public string? DocumentType { get; set; }
    public string? Language { get; set; }
    public string? Author { get; set; }

    public string? SourcePath { get; set; }
    public string? SourceFileName { get; set; }
    public long SourceBytes { get; set; }
    public string? SourceSha256 { get; set; }
    public DateTimeOffset? SourceModified { get; set; }
    public DateTimeOffset? IngestedAt { get; set; }

    public int? PageCount { get; set; }
    public int WordCount { get; set; }
    public bool OcrUsed { get; set; }

    /// <summary>Which model produced the AI-assigned metadata (e.g. "local:qwen3:8b").</summary>
    public string? MetadataModel { get; set; }
}
