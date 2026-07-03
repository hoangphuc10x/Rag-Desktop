using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using ClosedXML.Excel;

namespace Bind.Ingestion.Extraction;

/// <summary>Reads .xlsx workbooks with ClosedXML; each worksheet becomes a heading + a Markdown table.</summary>
public sealed class XlsxExtractor : IDocumentExtractor
{
    public string[] SupportedExtensions => new[] { ".xlsx" };

    public Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
        => Task.Run(() => ExtractCore(path, options, ct), ct);

    private static ExtractedDocument ExtractCore(string path, IngestionOptions options, CancellationToken ct)
    {
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = System.IO.Path.GetFileName(path),
            Extension = ".xlsx",
        };

        using var wb = new XLWorkbook(path);

        var props = wb.Properties;
        if (!string.IsNullOrWhiteSpace(props.Title)) doc.SourceProperties["title"] = props.Title;
        if (!string.IsNullOrWhiteSpace(props.Author)) doc.SourceProperties["author"] = props.Author;

        foreach (var ws in wb.Worksheets)
        {
            ct.ThrowIfCancellationRequested();
            doc.Blocks.Add(DocumentBlock.Head(ws.Name, 2));

            var used = ws.RangeUsed();
            if (used is null)
            {
                doc.Blocks.Add(DocumentBlock.Para("_(empty sheet)_"));
                continue;
            }

            int totalRows = used.RowCount();
            int cols = used.ColumnCount();
            int rows = Math.Min(totalRows, options.MaxSpreadsheetRows);

            var table = new List<List<string>>(rows);
            for (int r = 1; r <= rows; r++)
            {
                var row = new List<string>(cols);
                for (int c = 1; c <= cols; c++)
                {
                    string value;
                    try { value = used.Cell(r, c).GetFormattedString(); }
                    catch { value = string.Empty; }
                    row.Add(value.Replace("\r", " ").Replace("\n", " ").Trim());
                }
                table.Add(row);
            }

            doc.Blocks.Add(new DocumentBlock { Kind = BlockKind.Table, TableRows = table });

            if (totalRows > rows)
                doc.Blocks.Add(DocumentBlock.Para($"_[… {totalRows - rows} more rows omitted …]_"));
        }

        return doc;
    }
}
