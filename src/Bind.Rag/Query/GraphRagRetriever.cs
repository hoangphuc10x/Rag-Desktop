using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Rag.Embeddings;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Query;

/// <summary>Context assembled for answering: ranked chunks plus the graph neighbourhood that was traversed.</summary>
public sealed record RetrievedContext(
    IReadOnlyList<ChunkHit> Chunks,
    IReadOnlyList<EntityHit> Entities,
    IReadOnlyList<RelationRow> Relations,
    bool Ready,
    string? Note);

/// <summary>
/// Graph-RAG retrieval: vector search for chunks and entities, then expand the matched entities a few
/// hops through the knowledge graph and fold in the chunks that mention the expanded neighbourhood.
/// </summary>
public sealed class GraphRagRetriever
{
    private readonly RagStore _store;
    private readonly IEmbeddingModel _embed;
    private readonly GraphOptions _opts;
    private readonly ILogger _log;

    public GraphRagRetriever(RagStore store, IEmbeddingModel embed, GraphOptions opts, ILogger log)
    {
        _store = store;
        _embed = embed;
        _opts = opts;
        _log = log;
    }

    public async Task<RetrievedContext> RetrieveAsync(string question, CancellationToken ct)
    {
        if (!_embed.IsAvailable)
            return Empty("Embeddings not configured — cannot query RAG.");
        if (string.IsNullOrWhiteSpace(question))
            return Empty("Empty question.");

        var qv = await _embed.EmbedAsync(new[] { question }, ct);
        if (qv.Length == 0 || qv[0].Length == 0)
            return Empty("Failed to create an embedding for the question.");
        var qvec = qv[0];

        var vectorChunks = _store.SearchChunks(qvec, _opts.TopKChunks);
        var matchedEntities = _store.SearchEntities(qvec, _opts.TopEntities);

        // Seed graph expansion with vector-matched entities + entities mentioned by the top chunks.
        var seed = new HashSet<long>(matchedEntities.Select(e => e.Id));
        foreach (var id in _store.EntitiesForChunks(vectorChunks.Select(c => c.ChunkId)))
            seed.Add(id);

        var expanded = seed.Count > 0
            ? _store.NeighborsWithinHops(seed, _opts.MaxHops)
            : Array.Empty<long>();
        var graphChunks = expanded.Count > 0
            ? _store.ChunksForEntities(expanded, _opts.TopKChunks)
            : Array.Empty<ChunkHit>();
        var relations = expanded.Count > 0
            ? _store.RelationsAmong(expanded, 40)
            : Array.Empty<RelationRow>();

        var ranked = Merge(vectorChunks, graphChunks).Take(_opts.MaxContextChunks).ToList();
        if (ranked.Count == 0)
            return new RetrievedContext(ranked, matchedEntities, relations, Ready: true,
                Note: "No matching data in the RAG store yet (ingest documents first).");

        return new RetrievedContext(ranked, matchedEntities, relations, Ready: true, Note: null);
    }

    /// <summary>Combine vector hits (cosine score) with graph-reached chunks (corroboration bonus), deduped by id.</summary>
    private static IEnumerable<ChunkHit> Merge(IReadOnlyList<ChunkHit> vector, IReadOnlyList<ChunkHit> graph)
    {
        var byId = new Dictionary<long, ChunkHit>();
        foreach (var v in vector)
            byId[v.ChunkId] = v; // score = cosine similarity

        foreach (var g in graph)
        {
            if (byId.TryGetValue(g.ChunkId, out var existing))
                byId[g.ChunkId] = existing with { Score = existing.Score + 0.10 }; // graph corroborates a vector hit
            else
                byId[g.ChunkId] = g with { Score = 0.25 };                          // graph-only context
        }
        return byId.Values.OrderByDescending(c => c.Score);
    }

    private static RetrievedContext Empty(string note) =>
        new(Array.Empty<ChunkHit>(), Array.Empty<EntityHit>(), Array.Empty<RelationRow>(), Ready: false, Note: note);
}
