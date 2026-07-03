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
/// SQLite-backed store for the Graph-RAG index: documents, chunks (+ embeddings), entity nodes
/// (+ embeddings) and relation edges. Vector search uses the sqlite-vec extension when it can be
/// loaded, and otherwise falls back to brute-force cosine in C# (fine at desktop scale).
/// All methods are synchronous and serialised behind a lock — the single connection is not thread-safe.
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

            CREATE TABLE IF NOT EXISTS entities(
                id INTEGER PRIMARY KEY,
                name TEXT, norm_name TEXT UNIQUE, type TEXT, description TEXT,
                degree INTEGER DEFAULT 0, embedding BLOB);

            CREATE TABLE IF NOT EXISTS relations(
                id INTEGER PRIMARY KEY,
                src_entity_id INTEGER, dst_entity_id INTEGER,
                type TEXT, description TEXT, weight REAL DEFAULT 1.0, chunk_id INTEGER);
            CREATE INDEX IF NOT EXISTS ix_rel_src ON relations(src_entity_id);
            CREATE INDEX IF NOT EXISTS ix_rel_dst ON relations(dst_entity_id);

            CREATE TABLE IF NOT EXISTS chunk_entities(
                chunk_id INTEGER, entity_id INTEGER,
                PRIMARY KEY(chunk_id, entity_id));
            CREATE INDEX IF NOT EXISTS ix_ce_entity ON chunk_entities(entity_id);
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

    /// <summary>Insert or merge an entity by normalised name. Returns the entity id.</summary>
    public long UpsertEntity(string name, string? type, string? description, float[]? embedding)
    {
        var norm = Normalize(name);
        lock (_gate)
        {
            using var find = _conn.CreateCommand();
            find.CommandText = "SELECT id, description FROM entities WHERE norm_name = $n";
            find.Parameters.AddWithValue("$n", norm);
            using (var r = find.ExecuteReader())
            {
                if (r.Read())
                {
                    long id = r.GetInt64(0);
                    bool hadDesc = !r.IsDBNull(1) && r.GetString(1).Length > 0;
                    r.Close();
                    // Fill in a description if we didn't have one before.
                    if (!hadDesc && !string.IsNullOrWhiteSpace(description))
                    {
                        using var upd = _conn.CreateCommand();
                        upd.CommandText = "UPDATE entities SET description = $d WHERE id = $id";
                        upd.Parameters.AddWithValue("$d", description!);
                        upd.Parameters.AddWithValue("$id", id);
                        upd.ExecuteNonQuery();
                    }
                    return id;
                }
            }

            using var ins = _conn.CreateCommand();
            ins.CommandText = """
                INSERT INTO entities(name, norm_name, type, description, embedding)
                VALUES ($name, $norm, $type, $desc, $emb);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$name", name);
            ins.Parameters.AddWithValue("$norm", norm);
            ins.Parameters.AddWithValue("$type", (object?)type ?? DBNull.Value);
            ins.Parameters.AddWithValue("$desc", (object?)description ?? DBNull.Value);
            ins.Parameters.AddWithValue("$emb", (object?)ToBlob(embedding) ?? DBNull.Value);
            return (long)ins.ExecuteScalar()!;
        }
    }

    public void AddRelation(long srcId, long dstId, string? type, string? description, long? chunkId, double weight = 1.0)
    {
        if (srcId == dstId) return;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO relations(src_entity_id, dst_entity_id, type, description, weight, chunk_id)
                VALUES ($s, $d, $t, $desc, $w, $c);
                UPDATE entities SET degree = degree + 1 WHERE id IN ($s, $d);
                """;
            cmd.Parameters.AddWithValue("$s", srcId);
            cmd.Parameters.AddWithValue("$d", dstId);
            cmd.Parameters.AddWithValue("$t", (object?)type ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$desc", (object?)description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$w", weight);
            cmd.Parameters.AddWithValue("$c", (object?)chunkId ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void LinkChunkEntity(long chunkId, long entityId)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO chunk_entities(chunk_id, entity_id) VALUES ($c, $e)";
            cmd.Parameters.AddWithValue("$c", chunkId);
            cmd.Parameters.AddWithValue("$e", entityId);
            cmd.ExecuteNonQuery();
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

    public IReadOnlyList<EntityHit> SearchEntities(float[] query, int k)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            if (_vecAvailable)
            {
                try
                {
                    cmd.CommandText = """
                        SELECT id, name, type, description, vec_distance_cosine(embedding, vec_f32($q)) AS dist
                        FROM entities WHERE embedding IS NOT NULL ORDER BY dist ASC LIMIT $k;
                        """;
                    cmd.Parameters.AddWithValue("$q", ToJson(query));
                    cmd.Parameters.AddWithValue("$k", k);
                    using var r = cmd.ExecuteReader();
                    var hits = new List<EntityHit>();
                    while (r.Read())
                        hits.Add(new EntityHit(r.GetInt64(0), r.GetString(1),
                            r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                            1.0 - r.GetDouble(4)));
                    return hits;
                }
                catch (Exception ex) { _log.LogDebug(ex, "vec entity search failed; C# fallback."); }
            }

            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT id, name, type, description, embedding FROM entities WHERE embedding IS NOT NULL;";
            using var rr = cmd.ExecuteReader();
            var scored = new List<EntityHit>();
            while (rr.Read())
            {
                var emb = FromBlob((byte[])rr.GetValue(4));
                scored.Add(new EntityHit(rr.GetInt64(0), rr.GetString(1),
                    rr.IsDBNull(2) ? null : rr.GetString(2), rr.IsDBNull(3) ? null : rr.GetString(3),
                    Cosine(query, emb)));
            }
            return scored.OrderByDescending(h => h.Score).Take(k).ToList();
        }
    }

    /// <summary>Breadth-first expansion from seed entities over relation edges (both directions).</summary>
    public IReadOnlyList<long> NeighborsWithinHops(IEnumerable<long> seedIds, int hops)
    {
        lock (_gate)
        {
            var visited = new HashSet<long>(seedIds);
            var frontier = new List<long>(visited);
            for (int h = 0; h < hops && frontier.Count > 0; h++)
            {
                var ids = string.Join(",", frontier);
                if (ids.Length == 0) break;
                using var cmd = _conn.CreateCommand();
                cmd.CommandText =
                    $"SELECT src_entity_id, dst_entity_id FROM relations " +
                    $"WHERE src_entity_id IN ({ids}) OR dst_entity_id IN ({ids});";
                var next = new List<long>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    foreach (var id in new[] { r.GetInt64(0), r.GetInt64(1) })
                        if (visited.Add(id)) next.Add(id);
                }
                frontier = next;
            }
            return visited.ToList();
        }
    }

    /// <summary>Chunks that mention any of the given entities, scored by how many they mention.</summary>
    public IReadOnlyList<ChunkHit> ChunksForEntities(IEnumerable<long> entityIds, int limit)
    {
        var ids = entityIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<ChunkHit>();
        lock (_gate)
        {
            var inList = string.Join(",", ids);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT c.id, c.doc_id, c.ordinal, c.text, c.page_from, c.page_to, c.heading_path,
                       d.title, d.source_path, COUNT(*) AS hits
                FROM chunk_entities ce
                JOIN chunks c ON c.id = ce.chunk_id
                JOIN documents d ON d.id = c.doc_id
                WHERE ce.entity_id IN ({inList})
                GROUP BY c.id ORDER BY hits DESC LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<ChunkHit>();
            while (r.Read())
                list.Add(ReadChunkHit(r, score: r.GetInt32(9))); // score = mention count
            return list;
        }
    }

    /// <summary>Distinct entity ids mentioned by any of the given chunks.</summary>
    public IReadOnlyList<long> EntitiesForChunks(IEnumerable<long> chunkIds)
    {
        var ids = chunkIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<long>();
        lock (_gate)
        {
            var inList = string.Join(",", ids);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT DISTINCT entity_id FROM chunk_entities WHERE chunk_id IN ({inList});";
            using var r = cmd.ExecuteReader();
            var list = new List<long>();
            while (r.Read()) list.Add(r.GetInt64(0));
            return list;
        }
    }

    /// <summary>Relations whose both endpoints are within the given entity set (for display).</summary>
    public IReadOnlyList<RelationRow> RelationsAmong(IEnumerable<long> entityIds, int limit)
    {
        var ids = entityIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<RelationRow>();
        lock (_gate)
        {
            var inList = string.Join(",", ids);
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT rel.id, rel.src_entity_id, rel.dst_entity_id, s.name, t.name, rel.type, rel.description
                FROM relations rel
                JOIN entities s ON s.id = rel.src_entity_id
                JOIN entities t ON t.id = rel.dst_entity_id
                WHERE rel.src_entity_id IN ({inList}) AND rel.dst_entity_id IN ({inList})
                LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<RelationRow>();
            while (r.Read())
                list.Add(new RelationRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
            return list;
        }
    }

    public RagStats Stats()
    {
        lock (_gate)
        {
            return new RagStats(
                Documents: (int)Count("documents"),
                Chunks: (int)Count("chunks"),
                Entities: (int)Count("entities"),
                Relations: (int)Count("relations"),
                DatabasePath: DatabasePath,
                VectorAcceleration: _vecAvailable);
        }
    }

    public void Reset()
    {
        lock (_gate)
            Exec("DELETE FROM relations; DELETE FROM chunk_entities; DELETE FROM chunks; DELETE FROM entities; DELETE FROM documents;");
    }

    // ---- helpers -----------------------------------------------------------

    private void DeleteDocumentBySourceNoLock(string sourcePath)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM relations WHERE chunk_id IN (SELECT id FROM chunks WHERE doc_id IN (SELECT id FROM documents WHERE source_path = $s));
            DELETE FROM chunk_entities WHERE chunk_id IN (SELECT id FROM chunks WHERE doc_id IN (SELECT id FROM documents WHERE source_path = $s));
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

    internal static string Normalize(string name) =>
        name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormKC);

    public void Dispose()
    {
        _conn.Dispose();
    }
}
