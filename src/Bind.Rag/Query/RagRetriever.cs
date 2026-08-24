using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Rag.Embeddings;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Query;

/// <summary>Context assembled for answering: the chunks ranked by vector similarity.</summary>
public sealed record RetrievedContext(IReadOnlyList<ChunkHit> Chunks, bool Ready, string? Note);

/// <summary>Vector-search retrieval: embeds the question and ranks stored chunks by cosine similarity.</summary>
public sealed class RagRetriever
{
    private readonly RagStore _store;
    private readonly IEmbeddingModel _embed;
    private readonly RetrievalOptions _opts;
    private readonly ILogger _log;

    public RagRetriever(RagStore store, IEmbeddingModel embed, RetrievalOptions opts, ILogger log)
    {
        _store = store;
        _embed = embed;
        _opts = opts;
        _log = log;
    }

    public async Task<RetrievedContext> RetrieveAsync(string question, CancellationToken ct)
    {
        if (!_embed.IsAvailable)
            return Empty("Embeddings chưa cấu hình — không thể truy vấn RAG.");
        if (string.IsNullOrWhiteSpace(question))
            return Empty("Câu hỏi trống.");

        float[][] qv;
        try
        {
            qv = await _embed.EmbedAsync(new[] { question }, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // The embedding client (e.g. Ollama) reports IsAvailable=true unconditionally — it has no
            // way to know the server is down until it actually tries a call. Degrade gracefully instead
            // of letting a connection failure crash the whole ask/summarize/chat request.
            _log.LogWarning("Embedding call failed: {Msg}", ex.Message);
            return Empty($"Không kết nối được tới model embedding ({ex.Message}).");
        }
        if (qv.Length == 0 || qv[0].Length == 0)
            return Empty("Không tạo được embedding cho câu hỏi.");

        var chunks = _store.SearchChunks(qv[0], _opts.TopKChunks).Take(_opts.MaxContextChunks).ToList();
        if (chunks.Count == 0)
            return new RetrievedContext(chunks, Ready: true,
                Note: "Kho RAG chưa có dữ liệu phù hợp (hãy nạp tài liệu trước).");

        return new RetrievedContext(chunks, Ready: true, Note: null);
    }

    private static RetrievedContext Empty(string note) => new(Array.Empty<ChunkHit>(), Ready: false, Note: note);
}
