using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Bind.Ingestion.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Store;

/// <summary>
/// SQLite-backed store for the RAG index: documents and chunks (+ embeddings). Vector search uses
/// the sqlite-vec extension when it can be loaded, and otherwise falls back to brute-force cosine in
/// C# (fine at desktop scale). All methods are synchronous and serialised behind a lock — the single
/// connection is not thread-safe.
/// </summary>
public sealed class RagStore : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly bool _vecAvailable;

    public int Dimensions { get; }
    public string DatabasePath { get; }
    public bool VectorAcceleration => _vecAvailable;

    public RagStore(string dbPath, int dimensions, string? vecExtensionPath, ILogger log)
    {
        _log = log;
        Dimensions = dimensions;
        DatabasePath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);

        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString());
        _conn.Open();

        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        _vecAvailable = TryLoadVec(vecExtensionPath);
        CreateSchema();
    }

    // ---- schema ------------------------------------------------------------

    private void CreateSchema()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS documents(
                id INTEGER PRIMARY KEY,
                source_path TEXT, title TEXT, language TEXT, doc_type TEXT,
                sha256 TEXT, ingested_at TEXT, meta_json TEXT);

            CREATE TABLE IF NOT EXISTS chunks(
                id INTEGER PRIMARY KEY,
                doc_id INTEGER NOT NULL,
                ordinal INTEGER, text TEXT, char_count INTEGER,
                page_from INTEGER, page_to INTEGER, heading_path TEXT,
                embedding BLOB);
            CREATE INDEX IF NOT EXISTS ix_chunks_doc ON chunks(doc_id);
            """);
    }

    private bool TryLoadVec(string? explicitPath)
    {
        var candidate = explicitPath
            ?? Environment.GetEnvironmentVariable("SQLITE_VEC_PATH")
            ?? ProbeVecPath();
        if (string.IsNullOrWhiteSpace(candidate)) return false;

        try
        {
            _conn.EnableExtensions(true);
            _conn.LoadExtension(candidate);
            // Semantics self-test: identical vectors ~0 distance, orthogonal ~1.
            var same = ScalarDouble("SELECT vec_distance_cosine(vec_f32('[1,0]'), vec_f32('[1,0]'))");
            var orth = ScalarDouble("SELECT vec_distance_cosine(vec_f32('[1,0]'), vec_f32('[0,1]'))");
            bool ok = same is < 0.01 && orth is > 0.5;
            if (ok) _log.LogInformation("RAG: sqlite-vec loaded ({Path}); vector search accelerated.", candidate);
            else _log.LogWarning("RAG: sqlite-vec self-test failed; using C# cosine fallback.");
            return ok;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "RAG: sqlite-vec not loaded ({Path}); using C# cosine fallback.", candidate);
            return false;
        }
    }

    private static string? ProbeVecPath()
    {
        var rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        var ext = OperatingSystem.IsWindows() ? "dll" : OperatingSystem.IsMacOS() ? "dylib" : "so";
        var baseDir = AppContext.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "runtimes", rid, "native", $"vec0.{ext}"),
            Path.Combine(baseDir, $"vec0.{ext}"),
        })
            if (File.Exists(p)) return p;
        return null;
    }

    // ---- ingest ------------------------------------------------------------

    /// <summary>Insert a document row, replacing any prior document with the same source path.</summary>
    public long UpsertDocument(DocumentMetadata meta)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(meta.SourcePath))
                DeleteDocumentBySourceNoLock(meta.SourcePath!);

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO documents(source_path, title, language, doc_type, sha256, ingested_at, meta_json)
                VALUES ($src, $title, $lang, $type, $sha, $at, $meta);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$src", (object?)meta.SourcePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", (object?)meta.Title ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$lang", (object?)meta.Language ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$type", (object?)meta.DocumentType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sha", (object?)meta.SourceSha256 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", (meta.IngestedAt ?? DateTimeOffset.UtcNow).ToString("O"));
            cmd.Parameters.AddWithValue("$meta", DBNull.Value);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public long AddChunk(long docId, ChunkInput chunk, float[]? embedding)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO chunks(doc_id, ordinal, text, char_count, page_from, page_to, heading_path, embedding)
                VALUES ($doc, $ord, $text, $cc, $pf, $pt, $head, $emb);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$doc", docId);
            cmd.Parameters.AddWithValue("$ord", chunk.Ordinal);
            cmd.Parameters.AddWithValue("$text", chunk.Text);
            cmd.Parameters.AddWithValue("$cc", chunk.Text.Length);
            cmd.Parameters.AddWithValue("$pf", (object?)chunk.PageFrom ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pt", (object?)chunk.PageTo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$head", (object?)chunk.HeadingPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$emb", (object?)ToBlob(embedding) ?? DBNull.Value);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    // ---- retrieval ---------------------------------------------------------

    public IReadOnlyList<ChunkHit> SearchChunks(float[] query, int k)
    {
        lock (_gate)
        {
            if (_vecAvailable)
            {
                try { return SearchChunksVec(query, k); }
                catch (Exception ex) { _log.LogDebug(ex, "vec chunk search failed; C# fallback."); }
            }
            return SearchChunksBrute(query, k);
        }
    }

    private IReadOnlyList<ChunkHit> SearchChunksVec(float[] query, int k)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id, c.doc_id, c.ordinal, c.text, c.page_from, c.page_to, c.heading_path,
                   d.title, d.source_path,
                   vec_distance_cosine(c.embedding, vec_f32($q)) AS dist
            FROM chunks c JOIN documents d ON d.id = c.doc_id
            WHERE c.embedding IS NOT NULL
            ORDER BY dist ASC LIMIT $k;
            """;
        cmd.Parameters.AddWithValue("$q", ToJson(query));
        cmd.Parameters.AddWithValue("$k", k);
        using var r = cmd.ExecuteReader();
        var hits = new List<ChunkHit>();
        while (r.Read())
            hits.Add(ReadChunkHit(r, score: 1.0 - r.GetDouble(9)));
        return hits;
    }

    private IReadOnlyList<ChunkHit> SearchChunksBrute(float[] query, int k)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id, c.doc_id, c.ordinal, c.text, c.page_from, c.page_to, c.heading_path,
                   d.title, d.source_path, c.embedding
            FROM chunks c JOIN documents d ON d.id = c.doc_id
            WHERE c.embedding IS NOT NULL;
            """;
        using var r = cmd.ExecuteReader();
        var scored = new List<ChunkHit>();
        while (r.Read())
        {
            var emb = FromBlob((byte[])r.GetValue(9));
            scored.Add(ReadChunkHit(r, score: Cosine(query, emb)));
        }
        return scored.OrderByDescending(h => h.Score).Take(k).ToList();
    }

    private static ChunkHit ReadChunkHit(SqliteDataReader r, double score) => new(
        ChunkId: r.GetInt64(0), DocId: r.GetInt64(1), Ordinal: r.GetInt32(2), Text: r.GetString(3),
        PageFrom: r.IsDBNull(4) ? null : r.GetInt32(4), PageTo: r.IsDBNull(5) ? null : r.GetInt32(5),
        HeadingPath: r.IsDBNull(6) ? null : r.GetString(6),
        DocTitle: r.IsDBNull(7) ? null : r.GetString(7), SourcePath: r.IsDBNull(8) ? null : r.GetString(8),
        Score: score);

    public RagStats Stats()
    {
        lock (_gate)
        {
            return new RagStats(
                Documents: (int)Count("documents"),
                Chunks: (int)Count("chunks"),
                DatabasePath: DatabasePath,
                VectorAcceleration: _vecAvailable);
        }
    }

    public void Reset()
    {
        lock (_gate)
            Exec("DELETE FROM chunks; DELETE FROM documents;");
    }

    // ---- helpers -----------------------------------------------------------

    private void DeleteDocumentBySourceNoLock(string sourcePath)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM chunks WHERE doc_id IN (SELECT id FROM documents WHERE source_path = $s);
            DELETE FROM documents WHERE source_path = $s;
            """;
        cmd.Parameters.AddWithValue("$s", sourcePath);
        cmd.ExecuteNonQuery();
    }

    private long Count(string table)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)cmd.ExecuteScalar()!;
    }

    private void Exec(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private double? ScalarDouble(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? null : Convert.ToDouble(v, CultureInfo.InvariantCulture);
    }

    private static byte[]? ToBlob(float[]? v)
    {
        if (v is null || v.Length == 0) return null;
        var bytes = new byte[v.Length * 4];
        for (int i = 0; i < v.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), v[i]);
        return bytes;
    }

    private static float[] FromBlob(byte[] blob)
    {
        var v = new float[blob.Length / 4];
        for (int i = 0; i < v.Length; i++)
            v[i] = BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(i * 4, 4));
        return v;
    }

    private static string ToJson(float[] v)
    {
        var sb = new StringBuilder(v.Length * 8);
        sb.Append('[');
        for (int i = 0; i < v.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(v[i].ToString("R", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        return sb.ToString();
    }

    internal static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        if (na == 0 || nb == 0) return 0;
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    public void Dispose()
    {
        _conn.Dispose();
    }
}
