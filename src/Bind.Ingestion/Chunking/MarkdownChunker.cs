using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Bind.Ingestion.Chunking;

public sealed record TextChunk(int Index, string Text, int CharCount);

/// <summary>Splits a Markdown body into overlapping, size-bounded chunks suitable for embedding/RAG.</summary>
public static class MarkdownChunker
{
    private static readonly Regex ParagraphSplit = new(@"\n\s*\n", RegexOptions.Compiled);

    public static List<TextChunk> Chunk(string markdown, int maxChars, int overlapChars)
    {
        if (maxChars < 200) maxChars = 200;
        if (overlapChars < 0 || overlapChars >= maxChars) overlapChars = Math.Min(150, maxChars / 4);

        var paragraphs = ParagraphSplit.Split(markdown.Trim());
        var chunks = new List<TextChunk>();
        var buffer = new StringBuilder();

        void Flush()
        {
            var text = buffer.ToString().Trim();
            if (text.Length == 0) return;
            chunks.Add(new TextChunk(chunks.Count, text, text.Length));
            // Seed the next buffer with an overlap tail from the end of this chunk.
            var tail = text.Length > overlapChars ? text[^overlapChars..] : text;
            buffer.Clear();
            if (overlapChars > 0) buffer.Append(tail).Append("\n\n");
        }

        foreach (var raw in paragraphs)
        {
            var para = raw.Trim();
            if (para.Length == 0) continue;

            if (para.Length > maxChars)
            {
                // A single oversized paragraph: flush what we have, then hard-split it.
                Flush();
                foreach (var piece in HardSplit(para, maxChars))
                    chunks.Add(new TextChunk(chunks.Count, piece, piece.Length));
                continue;
            }

            if (buffer.Length + para.Length + 2 > maxChars && buffer.Length > 0)
                Flush();

            buffer.Append(para).Append("\n\n");
        }

        var last = buffer.ToString().Trim();
        if (last.Length > 0) chunks.Add(new TextChunk(chunks.Count, last, last.Length));

        return chunks;
    }

    private static IEnumerable<string> HardSplit(string text, int maxChars)
    {
        for (int i = 0; i < text.Length; i += maxChars)
            yield return text.Substring(i, Math.Min(maxChars, text.Length - i));
    }
}
