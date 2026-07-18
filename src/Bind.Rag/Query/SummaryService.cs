using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Chunking;
using Bind.Ingestion.Markdown;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Query;

/// <summary>Result of summarizing a whole document or one of its sections.</summary>
public sealed record SummaryResult(
    string Summary,
    string? SectionTitle,
    string? SectionPath,
    int SourceChars,
    bool Grounded,
    string? Note);

/// <summary>
/// Summarizes an ingested document, or a single chapter/section of it, by reading the structured
/// Markdown directly (headings preserved) — not the flattened RAG chunks. Long sections are
/// summarized map-reduce style so they fit small local models; short ones go in a single pass.
/// </summary>
public sealed class SummaryService
{
    private const string SystemPrompt =
        "You are a careful summarizer. Summarize the provided text faithfully and concisely. " +
        "Preserve key facts, names, figures and conclusions; do not invent anything. " +
        "ALWAYS write the summary in the SAME language as the text — never translate it. " +
        "Use short paragraphs or bullet points.";

    private const string ReducePrompt =
        "Below are partial summaries of consecutive parts of one section, in order. " +
        "Combine them into a single coherent summary without repetition, in the same language.";

    // A section shorter than this is summarized in one call; longer is split and map-reduced.
    private const int SingleShotChars = 12_000;
    private const int MapChunkChars = 6_000;

    private readonly IChatModel _chat;
    private readonly int _maxTokens;
    private readonly ILogger _log;

    public SummaryService(IChatModel chat, int maxTokens, ILogger log)
    {
        _chat = chat;
        _maxTokens = maxTokens;
        _log = log;
    }

    /// <summary>
    /// Summarize <paramref name="markdown"/>. When <paramref name="headingId"/> is given, only that
    /// heading's section (chapter + sub-sections) is summarized; otherwise the whole document.
    /// </summary>
    public async Task<SummaryResult> SummarizeAsync(string markdown, int? headingId, CancellationToken ct)
    {
        string text;
        string? sectionTitle = null, sectionPath = null;

        if (headingId is int id)
        {
            var section = MarkdownOutline.ExtractSection(markdown, id);
            if (section is null)
                return new SummaryResult("", null, null, 0, false, "Không tìm thấy mục đã chọn trong tài liệu.");
            text = section.Text;
            sectionTitle = section.Title;
            sectionPath = section.Path;
        }
        else
        {
            text = MarkdownOutline.StripFrontmatter(markdown).Trim();
        }

        if (text.Length == 0)
            return new SummaryResult("", sectionTitle, sectionPath, 0, false, "Mục này không có nội dung để tóm tắt.");

        if (!_chat.IsAvailable)
        {
            var excerpt = text.Length <= 800 ? text : text[..800] + "…";
            return new SummaryResult(excerpt, sectionTitle, sectionPath, text.Length, false,
                "Chưa cấu hình model tóm tắt — đang hiển thị đoạn trích đầu.");
        }

        try
        {
            var summary = text.Length <= SingleShotChars
                ? await SummarizeOnce(text, ct)
                : await SummarizeMapReduce(text, ct);
            return new SummaryResult(summary.Trim(), sectionTitle, sectionPath, text.Length, true, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("Summarization failed: {Msg}", ex.Message);
            var excerpt = text.Length <= 800 ? text : text[..800] + "…";
            return new SummaryResult(excerpt, sectionTitle, sectionPath, text.Length, false,
                $"Lỗi khi gọi model tóm tắt ({ex.Message}). Đang hiển thị đoạn trích.");
        }
    }

    private Task<string> SummarizeOnce(string text, CancellationToken ct) =>
        _chat.CompleteAsync(SystemPrompt, "TEXT:\n" + text, _maxTokens, ct);

    private async Task<string> SummarizeMapReduce(string text, CancellationToken ct)
    {
        var parts = MarkdownChunker.Chunk(text, MapChunkChars, overlapChars: 200);
        var partials = new List<string>(parts.Count);
        foreach (var part in parts)
        {
            ct.ThrowIfCancellationRequested();
            partials.Add(await _chat.CompleteAsync(SystemPrompt, "TEXT:\n" + part.Text, _maxTokens, ct));
        }

        if (partials.Count == 1) return partials[0];

        var sb = new StringBuilder();
        for (int i = 0; i < partials.Count; i++)
            sb.Append($"--- Part {i + 1} ---\n").Append(partials[i].Trim()).Append("\n\n");
        return await _chat.CompleteAsync(ReducePrompt, sb.ToString(), _maxTokens, ct);
    }
}
