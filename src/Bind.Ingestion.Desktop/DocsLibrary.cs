using System.Text.RegularExpressions;

namespace Bind.Ingestion.Desktop;

/// <summary>One ingested Markdown document available for summarization / display in the Sources panel.
/// <paramref name="SourceExt"/> (e.g. ".pdf") drives the file-type icon — unlike <c>document_type</c>,
/// which an AI metadata pass can freely rewrite to any string ("manual", "report"…), the original file
/// extension is a fixed, reliable signal.</summary>
public sealed record DocInfo(string Path, string Title, string? SourceExt, long? SizeBytes, int? PageCount);

/// <summary>
/// Locates and enumerates the Markdown files the ingestion pipeline writes to the project's
/// <c>docs/</c> folder. Used by the summarize feature, which reads the structured <c>.md</c>
/// directly (headings preserved) rather than the flattened RAG chunks.
/// </summary>
public static class DocsLibrary
{
    private static readonly Regex TitleLine = new(@"^title:\s*(.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex SourceFileLine = new(@"^source_file:\s*(.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex SourceBytesLine = new(@"^source_bytes:\s*(\d+)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex PageCountLine = new(@"^page_count:\s*(\d+)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Resolve the project's <c>docs/</c> folder by walking up from the app base directory to the
    /// folder holding the solution file; falls back to <c>&lt;fallbackBase&gt;/docs</c> for a published app.
    /// Kept in sync with where <see cref="Runner"/> writes converted Markdown.
    /// </summary>
    public static string ResolveDocsDir(string fallbackBase)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Bind.Ingestion.sln")))
                return Path.Combine(dir.FullName, "docs");
        }
        return Path.Combine(fallbackBase, "docs");
    }

    /// <summary>List the *.md documents in <paramref name="docsDir"/>, newest first, with display metadata.</summary>
    public static IReadOnlyList<DocInfo> List(string docsDir)
    {
        if (!Directory.Exists(docsDir)) return [];
        return Directory.EnumerateFiles(docsDir, "*.md", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => ReadInfo(f.FullName))
            .ToList();
    }

    /// <summary>
    /// Validate that <paramref name="requested"/> points at a *.md file inside <paramref name="docsDir"/>
    /// and return its full path, or null if it escapes the folder / doesn't exist. Prevents path traversal.
    /// </summary>
    public static string? SafePath(string docsDir, string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var rootFull = Path.GetFullPath(docsDir);
        var full = Path.GetFullPath(requested);
        if (!full.StartsWith(rootFull, StringComparison.Ordinal)) return null;
        if (!full.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        return full;
    }

    private static DocInfo ReadInfo(string path)
    {
        string title = Path.GetFileNameWithoutExtension(path);
        string? sourceExt = null;
        long? sizeBytes = null;
        int? pageCount = null;
        try
        {
            // Only the frontmatter block is needed; read a small prefix.
            using var reader = new StreamReader(path);
            var buffer = new char[2048];
            int n = reader.Read(buffer, 0, buffer.Length);
            var head = new string(buffer, 0, n);
            if (head.StartsWith("---"))
            {
                int end = head.IndexOf("\n---", 3, StringComparison.Ordinal);
                var fm = end > 0 ? head[..end] : head;

                var titleMatch = TitleLine.Match(fm);
                if (titleMatch.Success) title = titleMatch.Groups[1].Value.Trim().Trim('"', '\'');

                var fileMatch = SourceFileLine.Match(fm);
                if (fileMatch.Success)
                {
                    var ext = Path.GetExtension(fileMatch.Groups[1].Value.Trim().Trim('"', '\''));
                    sourceExt = string.IsNullOrEmpty(ext) ? null : ext.ToLowerInvariant();
                }

                var bytesMatch = SourceBytesLine.Match(fm);
                if (bytesMatch.Success && long.TryParse(bytesMatch.Groups[1].Value, out var b)) sizeBytes = b;

                var pagesMatch = PageCountLine.Match(fm);
                if (pagesMatch.Success && int.TryParse(pagesMatch.Groups[1].Value, out var p)) pageCount = p;
            }
        }
        catch { /* fall through to filename-only info */ }
        return new DocInfo(path, title, sourceExt, sizeBytes, pageCount);
    }
}
