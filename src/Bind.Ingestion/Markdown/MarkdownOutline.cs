using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Bind.Ingestion.Markdown;

/// <summary>A heading in a Markdown document's table of contents.</summary>
/// <param name="Id">Stable index of this heading within the document (0-based, document order).</param>
/// <param name="Level">ATX level 1–6 (number of leading '#').</param>
/// <param name="Title">The heading text without the leading '#'s.</param>
/// <param name="Path">Breadcrumb of ancestor titles + this one, joined by " › " (for display).</param>
public sealed record HeadingNode(int Id, int Level, string Title, string Path);

/// <summary>A single section's extracted content, keyed to a <see cref="HeadingNode.Id"/>.</summary>
public sealed record MarkdownSection(int Id, string Title, string Path, string Text);

/// <summary>
/// Reads the ATX-heading structure of a Markdown document so callers can present a table of
/// contents and pull out a single chapter/section by its heading id. Code fences (``` / ~~~) are
/// skipped so '#' lines inside code blocks are not mistaken for headings. Leading YAML frontmatter
/// is ignored.
/// </summary>
public static class MarkdownOutline
{
    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);

    /// <summary>Parse the heading list (document order). Empty when the document has no ATX headings.</summary>
    public static List<HeadingNode> Parse(string markdown)
    {
        var raw = Scan(StripFrontmatter(markdown));
        var nodes = new List<HeadingNode>(raw.Count);
        var trail = new List<(int Level, string Title)>();
        for (int i = 0; i < raw.Count; i++)
        {
            var h = raw[i];
            while (trail.Count > 0 && trail[^1].Level >= h.Level) trail.RemoveAt(trail.Count - 1);
            trail.Add((h.Level, h.Title));
            var path = string.Join(" › ", trail.Select(t => t.Title));
            nodes.Add(new HeadingNode(i, h.Level, h.Title, path));
        }
        return nodes;
    }

    /// <summary>
    /// Extract the section owned by <paramref name="headingId"/>: everything from that heading down
    /// to (but excluding) the next heading at the same or a higher level — i.e. the chapter plus all
    /// of its sub-sections. Returns null if the id is out of range.
    /// </summary>
    public static MarkdownSection? ExtractSection(string markdown, int headingId)
    {
        var body = StripFrontmatter(markdown);
        var raw = Scan(body);
        if (headingId < 0 || headingId >= raw.Count) return null;

        var self = raw[headingId];
        int start = self.LineStart;
        int end = body.Length;
        for (int i = headingId + 1; i < raw.Count; i++)
        {
            if (raw[i].Level <= self.Level) { end = raw[i].LineStart; break; }
        }

        var text = body[start..end].Trim();
        var nodes = Parse(markdown);
        var path = nodes.Count > headingId ? nodes[headingId].Path : self.Title;
        return new MarkdownSection(headingId, self.Title, path, text);
    }

    /// <summary>Strip a leading YAML frontmatter block (<c>---\n…\n---</c>) if present.</summary>
    public static string StripFrontmatter(string markdown)
    {
        if (markdown is null) return string.Empty;
        if (!markdown.StartsWith("---")) return markdown;
        // Find the closing fence on its own line after the opening one.
        int idx = markdown.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (idx < 0) return markdown;
        int nl = markdown.IndexOf('\n', idx + 1);
        return nl < 0 ? string.Empty : markdown[(nl + 1)..];
    }

    private readonly record struct RawHeading(int Level, string Title, int LineStart);

    private static List<RawHeading> Scan(string body)
    {
        var list = new List<RawHeading>();
        bool inFence = false;
        int offset = 0;
        foreach (var line in SplitKeepingOffsets(body))
        {
            var trimmed = line.Text.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
                inFence = !inFence;
            else if (!inFence)
            {
                var m = Heading.Match(line.Text);
                if (m.Success)
                    list.Add(new RawHeading(m.Groups[1].Value.Length, m.Groups[2].Value.Trim(), line.Start));
            }
            offset = line.Start + line.Text.Length;
        }
        _ = offset;
        return list;
    }

    private readonly record struct Line(string Text, int Start);

    private static IEnumerable<Line> SplitKeepingOffsets(string body)
    {
        int start = 0;
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] == '\n')
            {
                yield return new Line(body[start..i], start);
                start = i + 1;
            }
        }
        if (start <= body.Length) yield return new Line(body[start..], start);
    }
}
