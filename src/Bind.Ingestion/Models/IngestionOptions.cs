using System;

namespace Bind.Ingestion.Models;

/// <summary>Runtime options controlling a single ingestion run.</summary>
public sealed class IngestionOptions
{
    public string OutputDirectory { get; set; } = "out";

    /// <summary>
    /// Keep the source file's original base name for the output .md (and its assets folder) instead of
    /// slugifying it. Collisions are still de-duplicated with a short hash suffix.
    /// </summary>
    public bool PreserveOriginalFileName { get; set; } = false;

    /// <summary>Recurse into sub-directories when the input is a folder.</summary>
    public bool Recursive { get; set; } = true;

    /// <summary>Re-convert and overwrite an existing output file. When false, existing outputs are skipped.</summary>
    public bool Overwrite { get; set; } = true;

    /// <summary>Extract embedded images to a per-document assets folder and reference them from the Markdown.</summary>
    public bool ExtractImages { get; set; } = true;

    /// <summary>Run OCR on pages/images that contain little or no extractable text (requires tesseract + poppler).</summary>
    public bool EnableOcr { get; set; } = true;

    /// <summary>If a PDF page yields fewer than this many characters of text, treat it as scanned and try OCR.</summary>
    public int OcrMinCharsPerPage { get; set; } = 40;

    /// <summary>OCR languages passed to tesseract (e.g. "vie+eng").</summary>
    public string OcrLanguages { get; set; } = "vie+eng";

    /// <summary>Use the configured AI model to generate title/summary/tags/entities metadata.</summary>
    public bool GenerateAiMetadata { get; set; } = true;

    /// <summary>Also emit a <c>.chunks.json</c> sidecar with RAG-ready chunk boundaries.</summary>
    public bool WriteChunkSidecar { get; set; } = false;

    public int ChunkMaxChars { get; set; } = 1200;
    public int ChunkOverlapChars { get; set; } = 150;

    /// <summary>Maximum characters of document text handed to the AI for metadata generation.</summary>
    public int MaxAiInputChars { get; set; } = 12000;

    /// <summary>Maximum rows read from a spreadsheet worksheet (guards against huge tables).</summary>
    public int MaxSpreadsheetRows { get; set; } = 2000;

    public string[] IncludeExtensions { get; set; } =
    {
        ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".csv",
        ".txt", ".md", ".markdown", ".html", ".htm", ".rtf", ".pptx",
    };
}

/// <summary>Outcome of ingesting a single file.</summary>
public sealed class IngestionResult
{
    public required string SourcePath { get; init; }
    public string? OutputPath { get; set; }
    public bool Success { get; set; }
    public bool Skipped { get; set; }
    public string? SkipReason { get; set; }
    public string? Error { get; set; }
    public DocumentMetadata? Metadata { get; set; }
    public TimeSpan Duration { get; set; }

    public static IngestionResult Skip(string path, string reason) =>
        new() { SourcePath = path, Skipped = true, SkipReason = reason };

    public static IngestionResult Fail(string path, string error) =>
        new() { SourcePath = path, Error = error };
}
