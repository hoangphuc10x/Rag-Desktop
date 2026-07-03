using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bind.Ingestion.Models;
using Bind.Ingestion.Text;

namespace Bind.Ingestion.Markdown;

/// <summary>Renders extracted blocks into a clean Markdown body (no frontmatter).</summary>
public static class MarkdownRenderer
{
    public static string Render(ExtractedDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var block in doc.Blocks)
        {
            switch (block.Kind)
            {
                case BlockKind.Heading:
                    sb.Append(new string('#', Math.Clamp(block.Level, 1, 6))).Append(' ')
                      .Append(block.Text.Trim()).Append("\n\n");
                    break;

                case BlockKind.Paragraph:
                    if (!string.IsNullOrWhiteSpace(block.Text)) sb.Append(block.Text.Trim()).Append("\n\n");
                    break;

                case BlockKind.RawMarkdown:
                    if (!string.IsNullOrWhiteSpace(block.Text)) sb.Append(block.Text.Trim()).Append("\n\n");
                    break;

                case BlockKind.Quote:
                    foreach (var line in block.Text.Trim().Split('\n'))
                        sb.Append("> ").Append(line.Trim()).Append('\n');
                    sb.Append('\n');
                    break;

                case BlockKind.List:
                    if (block.ListItems is { Count: > 0 })
                    {
                        foreach (var item in block.ListItems)
                            sb.Append("- ").Append(item.Trim()).Append('\n');
                        sb.Append('\n');
                    }
                    break;

                case BlockKind.Code:
                    sb.Append("```\n").Append(block.Text.TrimEnd()).Append("\n```\n\n");
                    break;

                case BlockKind.Table:
                    RenderTable(sb, block.TableRows);
                    break;

                case BlockKind.Image:
                    RenderImage(sb, block);
                    break;

                case BlockKind.PageBreak:
                    sb.Append("\n---\n\n");
                    break;
            }
        }

        return TextUtils.NormalizeWhitespace(sb.ToString()) + "\n";
    }

    private static void RenderTable(StringBuilder sb, List<List<string>>? rows)
    {
        if (rows is null || rows.Count == 0) return;
        int cols = rows.Max(r => r.Count);
        if (cols == 0) return;

        string Cell(List<string> row, int i) =>
            i < row.Count ? row[i].Replace("|", "\\|").Replace("\n", " ").Trim() : string.Empty;

        // Header
        sb.Append("| ").Append(string.Join(" | ", Enumerable.Range(0, cols).Select(i => Cell(rows[0], i)))).Append(" |\n");
        // Separator
        sb.Append("| ").Append(string.Join(" | ", Enumerable.Repeat("---", cols))).Append(" |\n");
        // Body
        for (int r = 1; r < rows.Count; r++)
            sb.Append("| ").Append(string.Join(" | ", Enumerable.Range(0, cols).Select(i => Cell(rows[r], i)))).Append(" |\n");

        sb.Append('\n');
    }

    private static void RenderImage(StringBuilder sb, DocumentBlock block)
    {
        if (string.IsNullOrEmpty(block.ImagePath)) return;
        var alt = block.ImageAlt ?? block.ImageCaption ?? "image";
        alt = alt.Replace("]", " ").Replace("\n", " ").Trim();
        if (alt.Length > 120) alt = alt[..120];
        sb.Append("![").Append(alt).Append("](").Append(block.ImagePath).Append(")\n\n");
        if (!string.IsNullOrWhiteSpace(block.ImageCaption))
            sb.Append('*').Append(block.ImageCaption.Trim()).Append("*\n\n");
    }
}
