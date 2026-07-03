using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Query;

/// <summary>A source the answer drew on, numbered to match inline [n] markers.</summary>
public sealed record Citation(int Index, long ChunkId, string? DocTitle, string? SourcePath, int? Page, string Snippet);

/// <summary>The full answer payload returned to the UI/CLI.</summary>
public sealed record RagAnswer(
    string Answer,
    IReadOnlyList<Citation> Citations,
    IReadOnlyList<string> Entities,
    IReadOnlyList<string> Relations,
    bool Grounded,
    string? Note);

/// <summary>Turns a question into a grounded, cited answer using Graph-RAG retrieval + an LLM.</summary>
public sealed class AnswerService
{
    private const string SystemPrompt =
        "You answer strictly from the provided CONTEXT. Cite the sources you use inline as [1], [2], etc. " +
        "If the context does not contain the answer, say so honestly. Reply in the same language as the question.";

    private const int SnippetChars = 240;
    private const int MaxChunkChars = 1600;

    private readonly GraphRagRetriever _retriever;
    private readonly IChatModel _chat;
    private readonly int _maxTokens;
    private readonly ILogger _log;

    public AnswerService(GraphRagRetriever retriever, IChatModel chat, int maxTokens, ILogger log)
    {
        _retriever = retriever;
        _chat = chat;
        _maxTokens = maxTokens;
        _log = log;
    }

    public async Task<RagAnswer> AskAsync(string question, CancellationToken ct)
    {
        var ctx = await _retriever.RetrieveAsync(question, ct);
        var citations = ctx.Chunks
            .Select((c, i) => new Citation(i + 1, c.ChunkId, c.DocTitle, c.SourcePath, c.PageFrom, Snippet(c.Text)))
            .ToList();
        var entities = ctx.Entities.Select(e => e.Name).ToList();
        var relations = ctx.Relations
            .Select(r => $"{r.SrcName} —{r.Type ?? "liên quan"}→ {r.DstName}")
            .Distinct().ToList();

        if (!ctx.Ready || ctx.Chunks.Count == 0)
            return new RagAnswer(ctx.Note ?? "Không có ngữ cảnh phù hợp.", citations, entities, relations,
                Grounded: false, Note: ctx.Note);

        if (!_chat.IsAvailable)
        {
            // No LLM configured: return the most relevant snippets as an extractive fallback.
            var extractive = string.Join("\n\n", ctx.Chunks.Take(3).Select((c, i) => $"[{i + 1}] {Snippet(c.Text)}"));
            return new RagAnswer(extractive, citations, entities, relations, Grounded: false,
                Note: "Chưa cấu hình model trả lời — hiển thị trích đoạn liên quan nhất.");
        }

        var prompt = BuildPrompt(question, ctx.Chunks);
        try
        {
            var answer = await _chat.CompleteAsync(SystemPrompt, prompt, _maxTokens, ct);
            return new RagAnswer(answer.Trim(), citations, entities, relations, Grounded: true, Note: null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("Answer generation failed: {Msg}", ex.Message);
            var extractive = string.Join("\n\n", ctx.Chunks.Take(3).Select((c, i) => $"[{i + 1}] {Snippet(c.Text)}"));
            return new RagAnswer(extractive, citations, entities, relations, Grounded: false,
                Note: $"Lỗi khi gọi model trả lời ({ex.Message}). Hiển thị trích đoạn.");
        }
    }

    private static string BuildPrompt(string question, IReadOnlyList<ChunkHit> chunks)
    {
        var sb = new StringBuilder();
        sb.Append("CONTEXT:\n");
        for (int i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            var src = c.DocTitle ?? (c.SourcePath is null ? "?" : Path.GetFileName(c.SourcePath));
            var page = c.PageFrom is int p ? $", p.{p}" : "";
            sb.Append($"[{i + 1}] (nguồn: {src}{page})\n");
            sb.Append(Truncate(c.Text, MaxChunkChars)).Append("\n\n");
        }
        sb.Append("QUESTION: ").Append(question);
        return sb.ToString();
    }

    private static string Snippet(string text)
    {
        var t = text.Replace("\n", " ").Trim();
        return t.Length <= SnippetChars ? t : t[..SnippetChars] + "…";
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
