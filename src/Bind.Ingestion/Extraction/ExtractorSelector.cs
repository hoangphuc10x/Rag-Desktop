using System;
using System.IO;
using Bind.Ingestion.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Extraction;

/// <summary>Routes a file extension to the appropriate extractor.</summary>
public sealed class ExtractorSelector
{
    // PDF may be either the in-process PdfExtractor or the MarkerPdfExtractor (which itself
    // falls back to PdfExtractor), so it is held as the interface.
    private readonly IDocumentExtractor _pdf;
    private readonly PandocExtractor _pandoc;
    private readonly XlsxExtractor _xlsx;
    private readonly PlainTextExtractor _plain;

    public ExtractorSelector(IDocumentExtractor pdf, PandocExtractor pandoc, XlsxExtractor xlsx, PlainTextExtractor plain)
    {
        _pdf = pdf;
        _pandoc = pandoc;
        _xlsx = xlsx;
        _plain = plain;
    }

    /// <summary>
    /// Builds a selector with the standard set of extractors. PDFs go through the Marker service
    /// when <paramref name="marker"/> is enabled (with PdfPig fallback), otherwise PdfPig directly.
    /// </summary>
    public static ExtractorSelector CreateDefault(MarkerOptions? marker, IOcrEngine ocr, ILogger log)
    {
        var pdfPig = new PdfExtractor(ocr, log);
        IDocumentExtractor pdf = marker is { Enabled: true }
            ? new MarkerPdfExtractor(marker, pdfPig, log)
            : pdfPig;
        return new ExtractorSelector(pdf, new PandocExtractor(log), new XlsxExtractor(), new PlainTextExtractor());
    }

    /// <summary>Returns an extractor for the file, or null with a reason when unsupported.</summary>
    public (IDocumentExtractor? extractor, string? reason) Select(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => (_pdf, null),
            ".xlsx" => (_xlsx, null),
            ".txt" or ".md" or ".markdown" or ".csv" => (_plain, null),

            ".docx" or ".rtf" or ".odt" or ".epub" =>
                _pandoc.PandocAvailable ? (_pandoc, null) : (null, $"{ext} needs pandoc (install: brew install pandoc)"),

            ".html" or ".htm" =>
                _pandoc.PandocAvailable ? (_pandoc, null) : (_plain, null),

            ".doc" => (null, ".doc (legacy binary Word) is unsupported — save as .docx"),
            ".xls" => (null, ".xls (legacy binary Excel) is unsupported — save as .xlsx"),

            _ => (null, $"no extractor for '{ext}'"),
        };
    }
}
