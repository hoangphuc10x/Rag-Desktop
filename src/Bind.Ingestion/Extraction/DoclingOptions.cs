namespace Bind.Ingestion.Extraction;

/// <summary>Configuration for PDF → Markdown conversion via the local <c>docling</c> CLI.</summary>
public sealed class DoclingOptions
{
    /// <summary>When true, PDFs are converted with the Docling CLI instead of the in-process PdfPig extractor.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Name or full path of the Docling executable. Resolved on PATH when given as a bare name.</summary>
    public string Executable { get; set; } = "docling";

    /// <summary>
    /// Per-file conversion timeout. Docling on CPU can be slow, and the first run downloads its layout/OCR
    /// models (hundreds of MB), so this is generous.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 600;

    /// <summary>If Docling is unavailable or fails, fall back to the in-process PdfPig extractor.</summary>
    public bool FallbackToPdfPig { get; set; } = true;
}
