using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Embeddings;

/// <summary>Produces dense vector embeddings for text chunks.</summary>
public interface IEmbeddingModel
{
    string Name { get; }
    bool IsAvailable { get; }
    int Dimensions { get; }

    /// <summary>Embed a batch of texts. Result[i] corresponds to texts[i].</summary>
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

/// <summary>
/// Shared, single-slot progress state for the current ingest's slow step — embedding a chunk batch.
/// Polled by the desktop UI (<c>GET /api/progress</c>) so it shows a live percentage instead of the
/// request just running silently until it succeeds or fails. The app only ever runs one ingest at a
/// time, so a single instance (not one per request) is enough; <see cref="Snapshot"/> is safe to read
/// from another thread.
/// </summary>
public sealed class IngestProgress
{
    private volatile bool _active;
    private volatile int _done;
    private volatile int _total;
    private string _stage = "";

    /// <param name="stage">Short machine-readable phase name, e.g. "embedding" — the UI picks the
    /// label text from this.</param>
    public void Report(string stage, int done, int total)
    {
        _stage = stage;
        _total = total;
        _done = done;
        _active = done < total;
    }

    public (bool Active, string Stage, int Done, int Total) Snapshot() => (_active, _stage, _done, _total);
}

/// <summary>Used when embeddings are disabled/unconfigured. Never produces vectors.</summary>
public sealed class NullEmbeddingModel : IEmbeddingModel
{
    public string Name => "none";
    public bool IsAvailable => false;
    public int Dimensions => 0;
    public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
        Task.FromResult(Array.Empty<float[]>());
}

/// <summary>
/// OpenAI-compatible <c>/embeddings</c> client. Works with Ollama (bge-m3, nomic-embed-text) and OpenAI cloud.
/// Mirrors <c>OpenAiCompatibleChatModel</c>.
/// </summary>
public sealed class OpenAiCompatibleEmbeddingModel : IEmbeddingModel, IDisposable
{
    private static readonly JsonSerializerOptions RequestJson = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly string _model;
    private readonly int _batchSize;
    private readonly bool _requestDimensions;
    private readonly ILogger? _log;
    private readonly IngestProgress? _progress;

    public OpenAiCompatibleEmbeddingModel(string label, string baseUrl, string? apiKey, string model, int dimensions,
        int timeoutSeconds, int batchSize, ILogger? log = null, IngestProgress? progress = null)
    {
        Name = $"{label}:{model}";
        _model = model;
        Dimensions = dimensions;
        _batchSize = Math.Max(1, batchSize);
        // Only the "openai"-labeled endpoint (real OpenAI, or Gemini through its OpenAI-compat shim) is
        // known to honor an explicit `dimensions` truncation request (MRL-style — gemini-embedding-001
        // defaults to 3072d natively, and OpenAI's text-embedding-3-* default larger than 768d too, so
        // without this the returned vector silently wouldn't match Dimensions). Ollama/LM Studio models
        // (e.g. bge-m3) already return a fixed size with no such param, so leave those requests alone.
        _requestDimensions = label == "openai";
        _log = log;
        _progress = progress;
        _http = new HttpClient
        {
            BaseAddress = new Uri(EnsureTrailingSlash(baseUrl)),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    public string Name { get; }
    public bool IsAvailable => true;
    public int Dimensions { get; }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0) return Array.Empty<float[]>();

        // Only worth reporting progress when there's more than one batch — a single-batch call
        // (e.g. embedding one question) completes essentially at once.
        bool multiBatch = texts.Count > _batchSize;
        if (multiBatch) _progress?.Report("embedding", 0, texts.Count);

        var results = new List<float[]>(texts.Count);
        for (int offset = 0; offset < texts.Count; offset += _batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = texts.Skip(offset).Take(_batchSize).ToArray();
            var payload = new EmbedRequest(_model, batch, _requestDimensions ? Dimensions : null);

            using var resp = await _http.PostAsJsonAsync("embeddings", payload, RequestJson, ct);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var data = json.RootElement.GetProperty("data");
            foreach (var item in data.EnumerateArray())
                results.Add(ReadVector(item.GetProperty("embedding")));

            if (multiBatch)
            {
                int done = Math.Min(offset + batch.Length, texts.Count);
                int pct = (int)Math.Round(done * 100.0 / texts.Count);
                _log?.LogInformation("Embedding {Model}: {Done}/{Total} ({Pct}%)", _model, done, texts.Count, pct);
                _progress?.Report("embedding", done, texts.Count);
            }
        }
        return results.ToArray();
    }

    private static float[] ReadVector(JsonElement embedding)
    {
        var vec = new float[embedding.GetArrayLength()];
        int i = 0;
        foreach (var v in embedding.EnumerateArray())
            vec[i++] = v.GetSingle();
        return vec;
    }

    private static string EnsureTrailingSlash(string url) => url.EndsWith('/') ? url : url + "/";

    public void Dispose() => _http.Dispose();

    private sealed record EmbedRequest(string model, string[] input, int? dimensions);
}

/// <summary>Builds an <see cref="IEmbeddingModel"/> from <see cref="EmbeddingOptions"/>.</summary>
public static class EmbeddingModelFactory
{
    public static IEmbeddingModel Create(EmbeddingOptions options, ILogger log, IngestProgress? progress = null)
    {
        var provider = (options.Provider ?? "none").Trim().ToLowerInvariant();
        switch (provider)
        {
            case "none" or "off" or "disabled" or "":
                return new NullEmbeddingModel();
            case "local" or "ollama" or "lmstudio" or "openai":
            {
                var key = string.IsNullOrWhiteSpace(options.ApiKey)
                    ? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                    : options.ApiKey;
                log.LogInformation("Embeddings: {Provider} {Url} model {Model} ({Dim}d)",
                    provider, options.BaseUrl, options.Model, options.Dimensions);
                return new OpenAiCompatibleEmbeddingModel(provider, options.BaseUrl, key, options.Model,
                    options.Dimensions, options.TimeoutSeconds, options.BatchSize, log, progress);
            }
            default:
                log.LogWarning("Embeddings: unknown provider '{Provider}'. Vectors disabled.", provider);
                return new NullEmbeddingModel();
        }
    }
}
