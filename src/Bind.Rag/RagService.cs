using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Bind.Rag.Embeddings;
using Bind.Rag.Indexing;
using Bind.Rag.Query;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging;

namespace Bind.Rag;

/// <summary>
/// Facade that wires the Graph-RAG stack (store + embeddings + graph extraction + retrieval + answering)
/// from <see cref="RagOptions"/> and a chat model. Shared by the CLI and the desktop backend.
/// </summary>
public sealed class RagService : IDisposable
{
    private readonly GraphRagIndexer _indexer;
    private readonly AnswerService _answer;
    private readonly IEmbeddingModel _embed;
    private readonly bool _ownsStore;

    public RagStore Store { get; }
    public bool GraphEnabled { get; }

    private RagService(RagStore store, GraphRagIndexer indexer, AnswerService answer, IEmbeddingModel embed,
        bool graphEnabled, bool ownsStore)
    {
        Store = store;
        _indexer = indexer;
        _answer = answer;
        _embed = embed;
        GraphEnabled = graphEnabled;
        _ownsStore = ownsStore;
    }

    /// <summary>Create a service that owns a freshly-opened store at <paramref name="defaultDbPath"/> (used by the CLI).</summary>
    public static RagService Create(RagOptions options, IChatModel chat, int answerMaxTokens, string defaultDbPath, ILogger log)
    {
        var dbPath = string.IsNullOrWhiteSpace(options.DatabasePath) ? defaultDbPath : options.DatabasePath!;
        var store = new RagStore(dbPath, options.Embeddings.Dimensions, options.SqliteVecPath, log);
        return Create(options, chat, answerMaxTokens, store, log, ownsStore: true);
    }

    /// <summary>Create a service over an existing (shared) store — used by the desktop backend singleton.</summary>
    public static RagService Create(RagOptions options, IChatModel chat, int answerMaxTokens, RagStore store, ILogger log,
        bool ownsStore = false)
    {
        var embed = EmbeddingModelFactory.Create(options.Embeddings, log);
        bool graphEnabled = options.BuildGraph && chat.IsAvailable;
        GraphExtractor? graph = graphEnabled ? new GraphExtractor(chat, answerMaxTokens, log) : null;

        var indexer = new GraphRagIndexer(store, embed, graph, options.Graph, log);
        var retriever = new GraphRagRetriever(store, embed, options.Graph, log);
        var answer = new AnswerService(retriever, chat, answerMaxTokens, log);
        return new RagService(store, indexer, answer, embed, graphEnabled, ownsStore);
    }

    public bool EmbeddingsAvailable => _embed.IsAvailable;
    public string EmbeddingModelName => _embed.Name;

    public Task<IndexResult> IndexAsync(string markdown, DocumentMetadata meta, CancellationToken ct) =>
        _indexer.IndexAsync(markdown, meta, ct);

    public Task<RagAnswer> AskAsync(string question, CancellationToken ct) =>
        _answer.AskAsync(question, ct);

    public RagStats Stats() => Store.Stats();
    public void Reset() => Store.Reset();

    public void Dispose()
    {
        (_embed as IDisposable)?.Dispose();
        if (_ownsStore) Store.Dispose();
    }
}
