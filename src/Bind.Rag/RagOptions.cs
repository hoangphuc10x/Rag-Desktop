namespace Bind.Rag;

/// <summary>Configuration for the Graph-RAG store, embeddings and retrieval.</summary>
public sealed class RagOptions
{
    /// <summary>SQLite file backing the graph + vectors. Null → resolved next to the output dir.</summary>
    public string? DatabasePath { get; set; }

    /// <summary>Optional explicit path to the sqlite-vec loadable extension. Null → probe / fall back to C# cosine.</summary>
    public string? SqliteVecPath { get; set; }

    /// <summary>Build the knowledge graph (LLM triple extraction) at ingest time. When false, only vectors are indexed.</summary>
    public bool BuildGraph { get; set; } = true;

    public EmbeddingOptions Embeddings { get; set; } = new();
    public GraphOptions Graph { get; set; } = new();
}

/// <summary>Embedding model configuration (OpenAI-compatible, e.g. Ollama bge-m3).</summary>
public sealed class EmbeddingOptions
{
    /// <summary><c>local</c> (Ollama/OpenAI-compatible) or <c>none</c>.</summary>
    public string Provider { get; set; } = "local";

    /// <summary>Embedding model id. bge-m3 is 1024-dim and strong on Vietnamese.</summary>
    public string Model { get; set; } = "bge-m3";

    /// <summary>OpenAI-compatible base URL. Default is Ollama's local server.</summary>
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";

    public string? ApiKey { get; set; }

    /// <summary>Vector dimensionality. Must match the model (bge-m3 = 1024, nomic-embed-text = 768).</summary>
    public int Dimensions { get; set; } = 1024;

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Texts per embedding request (Ollama handles small batches best).</summary>
    public int BatchSize { get; set; } = 16;
}

/// <summary>Retrieval / graph-traversal tuning.</summary>
public sealed class GraphOptions
{
    /// <summary>Hops to expand from seed entities in the knowledge graph.</summary>
    public int MaxHops { get; set; } = 2;

    /// <summary>Chunks retrieved by vector search.</summary>
    public int TopKChunks { get; set; } = 12;

    /// <summary>Entities retrieved by vector search to seed graph expansion.</summary>
    public int TopEntities { get; set; } = 8;

    /// <summary>Max chunks assembled into the answer context (token-budget guard).</summary>
    public int MaxContextChunks { get; set; } = 10;

    public int ChunkMaxChars { get; set; } = 1200;
    public int ChunkOverlapChars { get; set; } = 150;
}
