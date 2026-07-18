using System.Text.RegularExpressions;

namespace Bind.Ingestion.Desktop;

/// <summary>One ingested Markdown document available for summarization.</summary>
public sealed record DocInfo(string Path, string Title);

/// <summary>
/// Locates and enumerates the Markdown files the ingestion pipeline writes to the project's
/// <c>docs/</c> folder. Used by the summarize feature, which reads the structured <c>.md</c>
/// directly (headings preserved) rather than the flattened RAG chunks.
/// </summary>
public static class DocsLibrary
{
    private static readonly Regex TitleLine = new(@"^title:\s*(.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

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

    /// <summary>List the *.md documents in <paramref name="docsDir"/>, newest first, with a display title.</summary>
    public static IReadOnlyList<DocInfo> List(string docsDir)
    {
        if (!Directory.Exists(docsDir)) return [];
        return Directory.EnumerateFiles(docsDir, "*.md", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new DocInfo(f.FullName, ReadTitle(f.FullName)))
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

    private static string ReadTitle(string path)
    {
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
                var m = TitleLine.Match(fm);
                if (m.Success)
                    return m.Groups[1].Value.Trim().Trim('"', '\'');
            }
        }
        catch { /* fall through to filename */ }
        return Path.GetFileNameWithoutExtension(path);
    }
}
