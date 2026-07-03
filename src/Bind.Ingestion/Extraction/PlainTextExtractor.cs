using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;

namespace Bind.Ingestion.Extraction;

/// <summary>
/// Handles text-native formats: plain text, Markdown (verbatim), CSV (as a table), and — as a fallback
/// when Pandoc is unavailable — a crude HTML tag strip.
/// </summary>
public sealed class PlainTextExtractor : IDocumentExtractor
{
    private static readonly Regex HtmlTag = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex ParagraphSplit = new(@"\n\s*\n", RegexOptions.Compiled);

    public string[] SupportedExtensions => new[] { ".txt", ".md", ".markdown", ".csv", ".html", ".htm" };

    public async Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = Path.GetFileName(path),
            Extension = ext,
        };

        var text = await File.ReadAllTextAsync(path, ct);

        switch (ext)
        {
            case ".md":
            case ".markdown":
                doc.Blocks.Add(DocumentBlock.Raw(text.Trim()));
                break;

            case ".csv":
                doc.Blocks.Add(BuildCsvTable(text, options.MaxSpreadsheetRows));
                break;

            case ".html":
            case ".htm":
                foreach (var para in SplitParagraphs(StripHtml(text)))
                    doc.Blocks.Add(DocumentBlock.Para(para));
                break;

            default: // .txt and anything else routed here
                foreach (var para in SplitParagraphs(text))
                    doc.Blocks.Add(DocumentBlock.Para(para));
                break;
        }

        return doc;
    }

    private static DocumentBlock BuildCsvTable(string csv, int maxRows)
    {
        var rows = ParseCsv(csv, maxRows);
        return new DocumentBlock { Kind = BlockKind.Table, TableRows = rows };
    }

    /// <summary>Minimal RFC-4180-style CSV parser (handles quoted fields, embedded commas and quotes).</summary>
    private static List<List<string>> ParseCsv(string text, int maxRows)
    {
        var rows = new List<List<string>>();
        var field = new StringBuilder();
        var current = new List<string>();
        bool inQuotes = false;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');

        void EndField() { current.Add(field.ToString()); field.Clear(); }
        void EndRow() { EndField(); rows.Add(current); current = new List<string>(); }

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
            }
            else
            {
                switch (ch)
                {
                    case '"': inQuotes = true; break;
                    case ',': EndField(); break;
                    case '\n':
                        EndRow();
                        if (rows.Count >= maxRows) return rows;
                        break;
                    default: field.Append(ch); break;
                }
            }
        }
        if (field.Length > 0 || current.Count > 0) EndRow();
        return rows;
    }

    private static string StripHtml(string html)
    {
        // Drop scripts/styles, then all tags, then decode a few common entities.
        html = Regex.Replace(html, @"<(script|style)\b[^>]*>.*?</\1>", " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        html = HtmlTag.Replace(html, "\n");
        html = System.Net.WebUtility.HtmlDecode(html);
        return html;
    }

    private static IEnumerable<string> SplitParagraphs(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var chunk in ParagraphSplit.Split(text))
        {
            var trimmed = chunk.Trim();
            if (trimmed.Length > 0) yield return trimmed;
        }
    }
}
