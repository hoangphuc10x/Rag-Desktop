using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Indexing;

public sealed record ExtractedEntity(string Name, string? Type, string? Description);
public sealed record ExtractedRelation(string Source, string Target, string? Type, string? Description);
public sealed record ExtractedGraph(IReadOnlyList<ExtractedEntity> Entities, IReadOnlyList<ExtractedRelation> Relations)
{
    public static readonly ExtractedGraph Empty = new(Array.Empty<ExtractedEntity>(), Array.Empty<ExtractedRelation>());
}

/// <summary>
/// Uses an <see cref="IChatModel"/> to extract a small knowledge graph (entities + relations) from a
/// chunk of text — the LightRAG-style building block of Graph-RAG ingestion. Parsing is defensive:
/// malformed model output yields an empty graph rather than an exception.
/// </summary>
public sealed class GraphExtractor
{
    private const string System =
        "You extract a knowledge graph from text. Reply with ONLY compact JSON — no prose, no markdown code fences.";

    private const string Template =
        """
        From the TEXT below, extract the key entities and the relationships between them.

        Return JSON exactly in this shape:
        {"entities":[{"name":"","type":"","description":""}],
         "relations":[{"source":"","target":"","type":"","description":""}]}

        Rules:
        - Keep entity "name" in the language of the text.
        - "type" is a short category: person, organization, location, concept, product, event, date, ...
        - "description" is one short sentence.
        - "source" and "target" MUST be names that appear in "entities".
        - Prefer a few high-signal entities over many trivial ones. If unsure, omit.

        TEXT:
        """;

    private readonly IChatModel _chat;
    private readonly int _maxTokens;
    private readonly ILogger _log;

    public GraphExtractor(IChatModel chat, int maxTokens, ILogger log)
    {
        _chat = chat;
        _maxTokens = maxTokens;
        _log = log;
    }

    public async Task<ExtractedGraph> ExtractAsync(string chunkText, CancellationToken ct)
    {
        if (!_chat.IsAvailable || string.IsNullOrWhiteSpace(chunkText)) return ExtractedGraph.Empty;
        try
        {
            var reply = await _chat.CompleteAsync(System, Template + chunkText, _maxTokens, ct);
            return Parse(reply);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Graph extraction call failed; skipping chunk.");
            return ExtractedGraph.Empty;
        }
    }

    internal static ExtractedGraph Parse(string? reply)
    {
        var json = ExtractJsonObject(reply);
        if (json is null) return ExtractedGraph.Empty;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var entities = new List<ExtractedEntity>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (root.TryGetProperty("entities", out var es) && es.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in es.EnumerateArray())
                {
                    var name = Str(e, "name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    name = name!.Trim();
                    if (!names.Add(name)) continue;
                    entities.Add(new ExtractedEntity(name, Str(e, "type"), Str(e, "description")));
                }
            }

            var relations = new List<ExtractedRelation>();
            if (root.TryGetProperty("relations", out var rs) && rs.ValueKind == JsonValueKind.Array)
            {
                foreach (var rel in rs.EnumerateArray())
                {
                    var src = Str(rel, "source")?.Trim();
                    var dst = Str(rel, "target")?.Trim();
                    if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst)) continue;
                    // Only keep edges whose endpoints are among the extracted entities.
                    if (!names.Contains(src!) || !names.Contains(dst!)) continue;
                    relations.Add(new ExtractedRelation(src!, dst!, Str(rel, "type"), Str(rel, "description")));
                }
            }

            return new ExtractedGraph(entities, relations);
        }
        catch (JsonException)
        {
            return ExtractedGraph.Empty;
        }
    }

    private static string? Str(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Pull the first well-formed JSON object out of a model reply (tolerates fences / prose).</summary>
    private static string? ExtractJsonObject(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        var s = reply.Trim();

        // Strip ```json ... ``` fences if present.
        int fence = s.IndexOf("```", StringComparison.Ordinal);
        if (fence >= 0)
        {
            int nl = s.IndexOf('\n', fence);
            int close = s.LastIndexOf("```", StringComparison.Ordinal);
            if (nl >= 0 && close > nl) s = s.Substring(nl + 1, close - nl - 1);
        }

        int start = s.IndexOf('{');
        int end = s.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return s.Substring(start, end - start + 1);
    }
}
