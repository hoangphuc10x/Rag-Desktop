namespace Bind.Rag.Store;

/// <summary>A chunk to be indexed.</summary>
public sealed record ChunkInput(int Ordinal, string Text, int? PageFrom, int? PageTo, string? HeadingPath);

/// <summary>A chunk retrieved from the store, with its owning document and a relevance score.</summary>
public sealed record ChunkHit(
    long ChunkId, long DocId, int Ordinal, string Text,
    int? PageFrom, int? PageTo, string? HeadingPath,
    string? DocTitle, string? SourcePath, double Score);

/// <summary>Counts describing the current store.</summary>
public sealed record RagStats(int Documents, int Chunks, string DatabasePath, bool VectorAcceleration);
