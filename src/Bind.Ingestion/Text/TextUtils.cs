using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Bind.Ingestion.Text;

/// <summary>Small, dependency-free text helpers used across the pipeline.</summary>
public static class TextUtils
{
    /// <summary>Vietnamese-specific letters (beyond plain ASCII + French-style accents).</summary>
    private const string VietnameseMarkers = "ăâđêôơưĂÂĐÊÔƠƯ" +
        "áàảãạấầẩẫậắằẳẵặéèẻẽẹếềểễệíìỉĩịóòỏõọốồổỗộớờởỡợúùủũụứừửữựýỳỷỹỵ";

    /// <summary>Very small heuristic language detector. Returns "vi", "en", or "und".</summary>
    public static string DetectLanguage(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "und";

        int letters = 0, viHits = 0, asciiLetters = 0;
        foreach (var ch in text)
        {
            if (char.IsLetter(ch))
            {
                letters++;
                if (VietnameseMarkers.IndexOf(ch) >= 0) viHits++;
                else if (ch < 128) asciiLetters++;
            }
        }
        if (letters == 0) return "und";

        // A meaningful fraction of Vietnamese-marked letters is a strong VI signal.
        if ((double)viHits / letters > 0.008) return "vi";
        if ((double)asciiLetters / letters > 0.6) return "en";
        return "und";
    }

    public static int WordCount(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    /// <summary>URL/filename-safe slug. Folds Vietnamese/Latin diacritics to ASCII.</summary>
    public static string Slugify(string value, int maxLength = 80)
    {
        if (string.IsNullOrWhiteSpace(value)) return "document";

        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue; // strip accents
            if (ch is 'đ' or 'Đ') { sb.Append('d'); continue; }
            if (char.IsLetterOrDigit(ch) && ch < 128) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is ' ' or '-' or '_' or '.') sb.Append('-');
        }

        var slug = sb.ToString();
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        slug = slug.Trim('-');
        if (slug.Length == 0) slug = "document";
        if (slug.Length > maxLength) slug = slug[..maxLength].Trim('-');
        return slug;
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ShortHash(string value)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    /// <summary>Truncate text at a UTF-16 boundary, appending an ellipsis marker when cut.</summary>
    public static string Truncate(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text;
        return text[..maxChars] + "\n\n[...truncated...]";
    }

    /// <summary>Collapse runs of blank lines to a maximum of one, and trim trailing whitespace per line.</summary>
    public static string NormalizeWhitespace(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        int blanks = 0;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0)
            {
                blanks++;
                if (blanks <= 1) sb.Append('\n');
            }
            else
            {
                blanks = 0;
                sb.Append(line).Append('\n');
            }
        }
        return sb.ToString().Trim('\n');
    }
}
