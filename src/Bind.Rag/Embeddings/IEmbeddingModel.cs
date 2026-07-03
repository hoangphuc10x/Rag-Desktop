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

/// <summary>Produces dense vector embeddings for text (used for both chunks and entities).</summary>
public interface IEmbeddingModel
{
    string Name { get; }
    bool IsAvailable { get; }
    int Dimensions { get; }

    /// <summary>Embed a batch of texts. Result[i] corresponds to texts[i].</summary>
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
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
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly int _batchSize;

    public OpenAiCompatibleEmbeddingModel(string label, string baseUrl, string? apiKey, string model, int dimensions,
        int timeoutSeconds, int batchSize)
    {
        Name = $"{label}:{model}";
        _model = model;
        Dimensions = dimensions;
        _batchSize = Math.Max(1, batchSize);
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

        var results = new List<float[]>(texts.Count);
        for (int offset = 0; offset < texts.Count; offset += _batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = texts.Skip(offset).Take(_batchSize).ToArray();
            var payload = new { model = _model, input = batch };

            using var resp = await _http.PostAsJsonAsync("embeddings", payload, ct);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var data = json.RootElement.GetProperty("data");
            foreach (var item in data.EnumerateArray())
                results.Add(ReadVector(item.GetProperty("embedding")));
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
}

/// <summary>Builds an <see cref="IEmbeddingModel"/> from <see cref="EmbeddingOptions"/>.</summary>
public static class EmbeddingModelFactory
{
    public static IEmbeddingModel Create(EmbeddingOptions options, ILogger log)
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
                    options.Dimensions, options.TimeoutSeconds, options.BatchSize);
            }
            default:
                log.LogWarning("Embeddings: unknown provider '{Provider}'. Vectors disabled.", provider);
                return new NullEmbeddingModel();
        }
    }
}
