using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Extraction;
using Bind.Ingestion.Models;
using Bind.Ingestion.Ocr;
using Bind.Rag.Indexing;
using Bind.Rag.Store;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bind.Ingestion.Tests;

public class GraphExtractorTests
{
    [Fact]
    public void Parses_entities_and_relations_from_fenced_json()
    {
        const string reply = """
            Sure, here you go:
            ```json
            {"entities":[{"name":"WOHHUP","type":"organization","description":"nhà thầu"},
                         {"name":"Nguyễn Văn A","type":"person","description":"kỹ sư"}],
             "relations":[{"source":"Nguyễn Văn A","target":"WOHHUP","type":"works_for","description":""}]}
            ```
            """;
        var g = GraphExtractor.Parse(reply);
        Assert.Equal(2, g.Entities.Count);
        Assert.Single(g.Relations);
        Assert.Equal("WOHHUP", g.Relations[0].Target);
    }

    [Fact]
    public void Drops_relations_with_unknown_endpoints()
    {
        const string reply = """{"entities":[{"name":"A"}],"relations":[{"source":"A","target":"Ghost"}]}""";
        var g = GraphExtractor.Parse(reply);
        Assert.Single(g.Entities);
        Assert.Empty(g.Relations); // "Ghost" isn't an extracted entity
    }

    [Fact]
    public void Returns_empty_on_garbage()
    {
        Assert.Empty(GraphExtractor.Parse("no json at all").Entities);
        Assert.Empty(GraphExtractor.Parse("").Entities);
        Assert.Empty(GraphExtractor.Parse("{ broken").Entities);
    }

    [Fact]
    public void StripFrontmatter_removes_leading_yaml_block()
    {
        const string md = "---\ntitle: X\nlanguage: vi\n---\n\n# Body\n\nHello.";
        var body = GraphRagIndexer.StripFrontmatter(md);
        Assert.StartsWith("# Body", body);
        Assert.DoesNotContain("title:", body);
    }
}

public class RagStoreTests
{
    private static string TempDb() =>
        Path.Combine(Path.GetTempPath(), "bind-rag-test-" + Guid.NewGuid().ToString("N")[..8] + ".db");

    [Fact]
    public void Chunk_vector_search_ranks_by_cosine()
    {
        var db = TempDb();
        try
        {
            using var store = new RagStore(db, dimensions: 3, vecExtensionPath: null, NullLogger.Instance);
            long docId = store.UpsertDocument(new DocumentMetadata { SourcePath = "a.pdf", Title = "Doc A" });

            store.AddChunk(docId, new ChunkInput(0, "về dầm thép", null, null, null), new[] { 1f, 0f, 0f });
            store.AddChunk(docId, new ChunkInput(1, "về bê tông", null, null, null), new[] { 0f, 1f, 0f });

            var hits = store.SearchChunks(new[] { 0.9f, 0.1f, 0f }, k: 2);
            Assert.Equal(2, hits.Count);
            Assert.Equal("về dầm thép", hits[0].Text);        // closest to [1,0,0]
            Assert.Equal("Doc A", hits[0].DocTitle);
            Assert.True(hits[0].Score > hits[1].Score);
        }
        finally { File.Delete(db); }
    }

    [Fact]
    public void Entities_merge_by_normalized_name_and_relations_expand()
    {
        var db = TempDb();
        try
        {
            using var store = new RagStore(db, dimensions: 3, vecExtensionPath: null, NullLogger.Instance);
            long doc = store.UpsertDocument(new DocumentMetadata { SourcePath = "a.pdf" });
            long chunk = store.AddChunk(doc, new ChunkInput(0, "text", null, null, null), new[] { 1f, 0f, 0f });

            long a1 = store.UpsertEntity("WOHHUP", "org", "nhà thầu", new[] { 1f, 0f, 0f });
            long a2 = store.UpsertEntity("wohhup", "org", null, null);   // same normalized name
            long b = store.UpsertEntity("Dự án X", "project", "toà nhà", new[] { 0f, 1f, 0f });
            Assert.Equal(a1, a2);

            store.LinkChunkEntity(chunk, a1);
            store.LinkChunkEntity(chunk, b);
            store.AddRelation(a1, b, "builds", null, chunk);

            var neighbors = store.NeighborsWithinHops(new[] { a1 }, hops: 1);
            Assert.Contains(b, neighbors);

            var chunks = store.ChunksForEntities(new[] { a1, b }, limit: 5);
            Assert.Single(chunks);

            var stats = store.Stats();
            Assert.Equal(1, stats.Documents);
            Assert.Equal(2, stats.Entities);
            Assert.Equal(1, stats.Relations);
        }
        finally { File.Delete(db); }
    }

    [Fact]
    public void Reingesting_same_source_replaces_chunks()
    {
        var db = TempDb();
        try
        {
            using var store = new RagStore(db, dimensions: 3, vecExtensionPath: null, NullLogger.Instance);
            long d1 = store.UpsertDocument(new DocumentMetadata { SourcePath = "a.pdf" });
            store.AddChunk(d1, new ChunkInput(0, "old", null, null, null), new[] { 1f, 0f, 0f });

            long d2 = store.UpsertDocument(new DocumentMetadata { SourcePath = "a.pdf" }); // same source
            store.AddChunk(d2, new ChunkInput(0, "new", null, null, null), new[] { 1f, 0f, 0f });

            Assert.Equal(1, store.Stats().Documents);
            var hits = store.SearchChunks(new[] { 1f, 0f, 0f }, k: 5);
            Assert.Single(hits);
            Assert.Equal("new", hits[0].Text);
        }
        finally { File.Delete(db); }
    }
}

public class DoclingExtractorTests
{
    private sealed class FakeFallback : IDocumentExtractor
    {
        public bool Called { get; private set; }
        public string[] SupportedExtensions => new[] { ".pdf" };
        public Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
        {
            Called = true;
            return Task.FromResult(new ExtractedDocument { SourcePath = path, SourceFileName = "f.pdf", Extension = ".pdf" });
        }
    }

    private static string TempPdf()
    {
        var p = Path.Combine(Path.GetTempPath(), "bind-docling-test-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        File.WriteAllBytes(p, new byte[] { 0x25, 0x50, 0x44, 0x46 }); // "%PDF"
        return p;
    }

    // A name that will never resolve on PATH, so DoclingAvailable is false and the CLI is never run.
    private static DoclingOptions MissingCli(bool fallback) =>
        new() { Executable = "docling-nonexistent-" + Guid.NewGuid().ToString("N")[..8], FallbackToPdfPig = fallback };

    [Fact]
    public async Task Missing_cli_falls_back_when_enabled()
    {
        var pdf = TempPdf();
        try
        {
            var fallback = new FakeFallback();
            var ex = new DoclingExtractor(MissingCli(fallback: true), fallback, NullLogger.Instance);

            var doc = await ex.ExtractAsync(pdf, new IngestionOptions(), CancellationToken.None);

            Assert.True(fallback.Called);
            Assert.Equal(pdf, doc.SourcePath);
        }
        finally { File.Delete(pdf); }
    }

    [Fact]
    public async Task Missing_cli_throws_when_fallback_disabled()
    {
        var pdf = TempPdf();
        try
        {
            var ex = new DoclingExtractor(MissingCli(fallback: false), new FakeFallback(), NullLogger.Instance);

            await Assert.ThrowsAnyAsync<Exception>(() =>
                ex.ExtractAsync(pdf, new IngestionOptions(), CancellationToken.None));
        }
        finally { File.Delete(pdf); }
    }

    [Fact]
    public void IsInstalled_is_false_for_unknown_executable()
    {
        Assert.False(DoclingExtractor.IsInstalled("docling-nonexistent-" + Guid.NewGuid().ToString("N")[..8]));
    }
}
