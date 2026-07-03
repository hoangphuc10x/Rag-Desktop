using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Chunking;
using Bind.Ingestion.Models;
using Bind.Rag.Embeddings;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Indexing;

public sealed record IndexResult(int Chunks, int Entities, int Relations, bool GraphBuilt, bool Embedded);

/// <summary>
/// Indexes one converted document into the Graph-RAG store: chunk → embed → (LLM) extract entities
/// &amp; relations → persist nodes/edges/vectors. Graph building and embedding each degrade gracefully
/// when their model is unavailable.
/// </summary>
public sealed class GraphRagIndexer
{
    private readonly RagStore _store;
    private readonly IEmbeddingModel _embed;
    private readonly GraphExtractor? _graph;
    private readonly GraphOptions _opts;
    private readonly ILogger _log;

    public GraphRagIndexer(RagStore store, IEmbeddingModel embed, GraphExtractor? graph, GraphOptions opts, ILogger log)
    {
        _store = store;
        _embed = embed;
        _graph = graph;
        _opts = opts;
        _log = log;
    }

    public async Task<IndexResult> IndexAsync(string markdown, DocumentMetadata meta, CancellationToken ct)
    {
        var body = StripFrontmatter(markdown);
        var chunks = MarkdownChunker.Chunk(body, _opts.ChunkMaxChars, _opts.ChunkOverlapChars);
        if (chunks.Count == 0)
            return new IndexResult(0, 0, 0, false, false);

        long docId = _store.UpsertDocument(meta);

        // 1. Embed + store chunks.
        float[][]? chunkVecs = null;
        if (_embed.IsAvailable)
            chunkVecs = await _embed.EmbedAsync(chunks.Select(c => c.Text).ToArray(), ct);

        var chunkIds = new long[chunks.Count];
        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var vec = chunkVecs is not null && i < chunkVecs.Length ? chunkVecs[i] : null;
            chunkIds[i] = _store.AddChunk(docId, new ChunkInput(i, chunks[i].Text, null, null, null), vec);
        }

        if (_graph is null)
            return new IndexResult(chunks.Count, 0, 0, false, chunkVecs is not null);

        // 2. Extract a small graph per chunk.
        var perChunk = new List<ExtractedGraph>(chunks.Count);
        var entityInfo = new Dictionary<string, ExtractedEntity>(StringComparer.Ordinal); // norm -> best info
        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var g = await _graph.ExtractAsync(chunks[i].Text, ct);
            perChunk.Add(g);
            foreach (var e in g.Entities)
            {
                var key = RagStore.Normalize(e.Name);
                if (!entityInfo.TryGetValue(key, out var existing))
                    entityInfo[key] = e;
                else if (string.IsNullOrWhiteSpace(existing.Description) && !string.IsNullOrWhiteSpace(e.Description))
                    entityInfo[key] = existing with { Description = e.Description, Type = existing.Type ?? e.Type };
            }
        }

        // 3. Embed + upsert entities, then wire relations and chunk↔entity links.
        var unique = entityInfo.Values.ToList();
        float[][]? entVecs = null;
        if (_embed.IsAvailable && unique.Count > 0)
            entVecs = await _embed.EmbedAsync(unique.Select(EntityEmbedText).ToArray(), ct);

        var nameToId = new Dictionary<string, long>(StringComparer.Ordinal);
        for (int j = 0; j < unique.Count; j++)
        {
            var e = unique[j];
            var vec = entVecs is not null && j < entVecs.Length ? entVecs[j] : null;
            long id = _store.UpsertEntity(e.Name, e.Type, e.Description, vec);
            nameToId[RagStore.Normalize(e.Name)] = id;
        }

        int relationCount = 0;
        for (int i = 0; i < perChunk.Count; i++)
        {
            foreach (var e in perChunk[i].Entities)
                if (nameToId.TryGetValue(RagStore.Normalize(e.Name), out var eid))
                    _store.LinkChunkEntity(chunkIds[i], eid);

            foreach (var r in perChunk[i].Relations)
            {
                if (nameToId.TryGetValue(RagStore.Normalize(r.Source), out var sid) &&
                    nameToId.TryGetValue(RagStore.Normalize(r.Target), out var did))
                {
                    _store.AddRelation(sid, did, r.Type, r.Description, chunkIds[i]);
                    relationCount++;
                }
            }
        }

        _log.LogInformation("Indexed {Chunks} chunk, {Entities} entities, {Relations} relations from {Doc}",
            chunks.Count, unique.Count, relationCount, meta.SourceFileName ?? meta.SourcePath);

        return new IndexResult(chunks.Count, unique.Count, relationCount, true, chunkVecs is not null);
    }

    private static string EntityEmbedText(ExtractedEntity e)
    {
        var s = e.Name;
        if (!string.IsNullOrWhiteSpace(e.Type)) s += $" ({e.Type})";
        if (!string.IsNullOrWhiteSpace(e.Description)) s += $": {e.Description}";
        return s;
    }

    /// <summary>Remove a leading YAML frontmatter block (--- ... ---) so it isn't indexed as content.</summary>
    internal static string StripFrontmatter(string md)
    {
        if (!md.StartsWith("---", StringComparison.Ordinal)) return md;
        int end = md.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return md;
        int after = md.IndexOf('\n', end + 1);
        return after >= 0 ? md[(after + 1)..].TrimStart('\n', '\r') : string.Empty;
    }
}
