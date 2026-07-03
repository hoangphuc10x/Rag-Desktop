namespace Bind.Rag.Store;

/// <summary>A chunk to be indexed.</summary>
public sealed record ChunkInput(int Ordinal, string Text, int? PageFrom, int? PageTo, string? HeadingPath);

/// <summary>A chunk retrieved from the store, with its owning document and a relevance score.</summary>
public sealed record ChunkHit(
    long ChunkId, long DocId, int Ordinal, string Text,
    int? PageFrom, int? PageTo, string? HeadingPath,
    string? DocTitle, string? SourcePath, double Score);

/// <summary>An entity node retrieved from the graph.</summary>
public sealed record EntityHit(long Id, string Name, string? Type, string? Description, double Score);

/// <summary>An edge between two entities, with resolved endpoint names for display.</summary>
public sealed record RelationRow(long Id, long SrcId, long DstId, string SrcName, string DstName, string? Type, string? Description);

/// <summary>Counts describing the current store.</summary>
public sealed record RagStats(int Documents, int Chunks, int Entities, int Relations, string DatabasePath, bool VectorAcceleration);
