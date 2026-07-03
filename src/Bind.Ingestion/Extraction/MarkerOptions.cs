namespace Bind.Ingestion.Extraction;

/// <summary>Configuration for the external Python Marker PDF service.</summary>
public sealed class MarkerOptions
{
    /// <summary>When true, PDFs are converted by the Marker service instead of the in-process PdfPig extractor.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Base URL of the Marker FastAPI service (see <c>services/marker-pdf</c>).</summary>
    public string BaseUrl { get; set; } = "http://localhost:8100";

    /// <summary>Per-file conversion timeout. Marker on CPU can be slow, so this is generous.</summary>
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>If the service is unreachable, fall back to the in-process PdfPig extractor.</summary>
    public bool FallbackToPdfPig { get; set; } = true;
}
