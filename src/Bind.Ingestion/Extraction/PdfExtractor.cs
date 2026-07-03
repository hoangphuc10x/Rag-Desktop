using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Bind.Ingestion.Extraction;

/// <summary>
/// Extracts text (in reading order) from PDFs using PdfPig. For pages with little or no
/// extractable text (scanned documents) it falls back to OCR on embedded images.
/// </summary>
public sealed class PdfExtractor : IDocumentExtractor
{
    private static readonly Regex ParagraphSplit = new(@"\n\s*\n", RegexOptions.Compiled);
    private static readonly Regex SingleNewline = new(@"(?<!\n)\n(?!\n)", RegexOptions.Compiled);

    private readonly IOcrEngine _ocr;
    private readonly ILogger _log;

    public PdfExtractor(IOcrEngine ocr, ILogger log)
    {
        _ocr = ocr;
        _log = log;
    }

    public string[] SupportedExtensions => new[] { ".pdf" };

    public async Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = System.IO.Path.GetFileName(path),
            Extension = ".pdf",
        };

        using var pdf = PdfDocument.Open(path);
        CaptureInformation(pdf, doc);
        doc.PageCount = pdf.NumberOfPages;

        foreach (var page in pdf.GetPages())
        {
            ct.ThrowIfCancellationRequested();

            string text = SafeGetText(page);
            bool hasText = text.Trim().Length >= options.OcrMinCharsPerPage;

            if (hasText)
            {
                foreach (var para in SplitParagraphs(text))
                    doc.Blocks.Add(DocumentBlock.Para(para, page.Number));
            }

            // Gather images if we need them (for output) or for OCR on a sparse page.
            bool needImages = options.ExtractImages || (!hasText && options.EnableOcr && _ocr.IsAvailable);
            if (!needImages) continue;

            foreach (var image in EnumerateImages(page))
            {
                ct.ThrowIfCancellationRequested();
                var bytes = TryGetPngBytes(image);
                if (bytes is null) continue;

                string? ocrText = null;
                if (!hasText && options.EnableOcr && _ocr.IsAvailable)
                {
                    ocrText = await _ocr.RecognizeAsync(bytes, options.OcrLanguages, ct);
                    if (!string.IsNullOrWhiteSpace(ocrText))
                    {
                        doc.UsedOcr = true;
                        foreach (var para in SplitParagraphs(ocrText))
                            doc.Blocks.Add(DocumentBlock.Para(para, page.Number));
                    }
                }

                if (options.ExtractImages)
                {
                    doc.Blocks.Add(new DocumentBlock
                    {
                        Kind = BlockKind.Image,
                        PageNumber = page.Number,
                        ImageBytes = bytes,
                        ImageMimeType = "image/png",
                        ImageAlt = string.IsNullOrWhiteSpace(ocrText) ? null : Collapse(ocrText),
                    });
                }
            }
        }

        return doc;
    }

    private static void CaptureInformation(PdfDocument pdf, ExtractedDocument doc)
    {
        var info = pdf.Information;
        if (info is null) return;
        if (!string.IsNullOrWhiteSpace(info.Title)) doc.SourceProperties["title"] = info.Title;
        if (!string.IsNullOrWhiteSpace(info.Author)) doc.SourceProperties["author"] = info.Author;
        if (!string.IsNullOrWhiteSpace(info.Subject)) doc.SourceProperties["subject"] = info.Subject;
        if (!string.IsNullOrWhiteSpace(info.Keywords)) doc.SourceProperties["keywords"] = info.Keywords;
    }

    private string SafeGetText(Page page)
    {
        try
        {
            // Reading-order aware extraction; falls back to raw page text on failure.
            return ContentOrderTextExtractor.GetText(page) ?? page.Text ?? string.Empty;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "ContentOrderTextExtractor failed on page {Page}; using raw text.", page.Number);
            try { return page.Text ?? string.Empty; } catch { return string.Empty; }
        }
    }

    private IEnumerable<IPdfImage> EnumerateImages(Page page)
    {
        try { return page.GetImages().ToList(); }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "GetImages failed on page {Page}.", page.Number);
            return Enumerable.Empty<IPdfImage>();
        }
    }

    private byte[]? TryGetPngBytes(IPdfImage image)
    {
        try
        {
            if (image.TryGetPng(out var png) && png is { Length: > 0 }) return png;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "TryGetPng failed for an embedded image.");
        }
        return null;
    }

    private static readonly Regex MultiSpace = new(@"[ \t]{2,}", RegexOptions.Compiled);

    private static IEnumerable<string> SplitParagraphs(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var chunk in ParagraphSplit.Split(text))
        {
            // Join wrapped lines within a paragraph, then collapse column-padding runs of spaces.
            var joined = SingleNewline.Replace(chunk, " ");
            joined = MultiSpace.Replace(joined, " ").Trim();
            if (joined.Length > 0) yield return joined;
        }
    }

    private static string Collapse(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();
}
