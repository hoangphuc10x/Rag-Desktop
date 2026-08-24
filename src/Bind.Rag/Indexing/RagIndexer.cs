using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Chunking;
using Bind.Ingestion.Models;
using Bind.Rag.Embeddings;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Indexing;

public sealed record IndexResult(int Chunks, bool Embedded);

/// <summary>Indexes one converted document into the RAG store: chunk → embed → persist vectors.
/// Embedding degrades gracefully when the model is unavailable (chunks are still stored, unsearchable).</summary>
public sealed class RagIndexer
{
    private readonly RagStore _store;
    private readonly IEmbeddingModel _embed;
    private readonly RetrievalOptions _opts;
    private readonly ILogger _log;

    public RagIndexer(RagStore store, IEmbeddingModel embed, RetrievalOptions opts, ILogger log)
    {
        _store = store;
        _embed = embed;
        _opts = opts;
        _log = log;
    }

    public async Task<IndexResult> IndexAsync(string markdown, DocumentMetadata meta, CancellationToken ct)
    {
        var body = StripFrontmatter(markdown);
        var chunks = MarkdownChunker.Chunk(body, _opts.ChunkMaxChars, _opts.ChunkOverlapChars);
        if (chunks.Count == 0)
            return new IndexResult(0, false);

        long docId = _store.UpsertDocument(meta);

        float[][]? chunkVecs = null;
        if (_embed.IsAvailable)
            chunkVecs = await _embed.EmbedAsync(chunks.Select(c => c.Text).ToArray(), ct);

        for (int i = 0; i < chunks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var vec = chunkVecs is not null && i < chunkVecs.Length ? chunkVecs[i] : null;
            _store.AddChunk(docId, new ChunkInput(i, chunks[i].Text, null, null, null), vec);
        }

        _log.LogInformation("Indexed {Chunks} chunk from {Doc}", chunks.Count, meta.SourceFileName ?? meta.SourcePath);
        return new IndexResult(chunks.Count, chunkVecs is not null);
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
