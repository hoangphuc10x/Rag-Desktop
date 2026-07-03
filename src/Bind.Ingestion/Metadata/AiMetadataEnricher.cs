using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Bind.Ingestion.Text;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Metadata;

/// <summary>Uses the configured chat model to assign a title, summary, tags, entities and document type.</summary>
public sealed class AiMetadataEnricher : IMetadataEnricher
{
    private const string SystemPrompt =
        "You are a meticulous document cataloguer for a retrieval system. " +
        "Given a document, you produce concise, accurate metadata. " +
        "Write the title and summary in the SAME language as the document (Vietnamese or English). " +
        "Respond with a SINGLE minified JSON object and nothing else — no prose, no markdown fences, no explanation.";

    private readonly IChatModel _chat;
    private readonly IngestionOptions _options;
    private readonly ILogger _log;

    public AiMetadataEnricher(IChatModel chat, IngestionOptions options, ILogger log)
    {
        _chat = chat;
        _options = options;
        _log = log;
    }

    public async Task EnrichAsync(ExtractedDocument doc, DocumentMetadata metadata, string markdownPreview, CancellationToken ct)
    {
        if (!_chat.IsAvailable) return;
        if (string.IsNullOrWhiteSpace(markdownPreview)) return;

        var input = TextUtils.Truncate(markdownPreview, _options.MaxAiInputChars);
        var userPrompt =
            $"File name: {doc.SourceFileName}\n\n" +
            "Produce a JSON object with exactly these keys:\n" +
            "{\n" +
            "  \"title\": string,            // a clear, human-readable title\n" +
            "  \"summary\": string,          // 2-4 sentences capturing the document's purpose and content\n" +
            "  \"language\": string,         // ISO code, e.g. \"vi\" or \"en\"\n" +
            "  \"document_type\": string,    // e.g. contract, report, drawing-spec, invoice, manual, email, memo\n" +
            "  \"tags\": string[],           // 5-10 short lowercase topical tags\n" +
            "  \"keywords\": string[],       // salient keywords/phrases from the text\n" +
            "  \"entities\": string[]        // notable people, organizations, projects, places, product/part codes\n" +
            "}\n\n" +
            "Document content follows:\n---\n" + input;

        const int metadataMaxTokens = 1024;
        string raw;
        try
        {
            raw = await _chat.CompleteAsync(SystemPrompt, userPrompt, metadataMaxTokens, ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning("AI metadata call failed ({Model}): {Message}", _chat.Name, ex.Message);
            return;
        }

        var jsonText = ExtractJsonObject(raw);
        if (jsonText is null)
        {
            _log.LogDebug("AI metadata response had no JSON object. Raw: {Raw}", Trim(raw));
            return;
        }

        try
        {
            using var json = JsonDocument.Parse(jsonText);
            var root = json.RootElement;

            var title = GetString(root, "title");
            if (!string.IsNullOrWhiteSpace(title)) metadata.Title = title.Trim();

            var summary = GetString(root, "summary");
            if (!string.IsNullOrWhiteSpace(summary)) metadata.Summary = summary.Trim();

            var docType = GetString(root, "document_type");
            if (!string.IsNullOrWhiteSpace(docType)) metadata.DocumentType = docType.Trim();

            var lang = GetString(root, "language");
            if (!string.IsNullOrWhiteSpace(lang)) metadata.Language = lang.Trim().ToLowerInvariant();

            var tags = GetStringArray(root, "tags");
            if (tags.Count > 0) metadata.Tags = tags;

            var keywords = GetStringArray(root, "keywords");
            if (keywords.Count > 0) metadata.Keywords = keywords;

            var entities = GetStringArray(root, "entities");
            if (entities.Count > 0) metadata.Entities = entities;

            metadata.MetadataModel = _chat.Name;
        }
        catch (JsonException ex)
        {
            _log.LogDebug(ex, "Failed to parse AI metadata JSON.");
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static List<string> GetStringArray(JsonElement root, string name)
    {
        var list = new List<string>();
        if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var s = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Extracts the first balanced top-level JSON object from a possibly noisy response
    /// (tolerates code fences and reasoning preambles such as Qwen's &lt;think&gt; blocks).</summary>
    internal static string? ExtractJsonObject(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int start = text.IndexOf('{');
        if (start < 0) return null;

        int depth = 0;
        bool inString = false, escape = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
            }
            else
            {
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return text.Substring(start, i - start + 1);
                }
            }
        }
        return null;
    }

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "…";
}
