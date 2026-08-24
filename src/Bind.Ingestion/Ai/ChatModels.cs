using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Models.Messages;
using Bind.Ingestion.Abstractions;

namespace Bind.Ingestion.Ai;

/// <summary>Used when no AI provider is configured. Never returns text.</summary>
public sealed class NullChatModel : IChatModel
{
    public string Name => "none";
    public bool IsAvailable => false;
    public Task<string> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct) =>
        Task.FromResult(string.Empty);
}

/// <summary>
/// OpenAI-compatible <c>/chat/completions</c> client. Works with a local server
/// (Ollama, LM Studio, llama.cpp <c>llama-server</c>) and with OpenAI cloud.
/// </summary>
public sealed class OpenAiCompatibleChatModel : IChatModel
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly double _temperature;
    private readonly string _label;

    public OpenAiCompatibleChatModel(string label, string baseUrl, string? apiKey, string model, double temperature, int timeoutSeconds)
    {
        _label = label;
        _model = model;
        _temperature = temperature;
        _http = new HttpClient
        {
            BaseAddress = new Uri(EnsureTrailingSlash(baseUrl)),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    public string Name => $"{_label}:{_model}";
    public bool IsAvailable => true;

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
    {
        var payload = new
        {
            model = _model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt },
            },
            max_tokens = maxTokens,
            temperature = _temperature,
            stream = false,
        };

        using var resp = await _http.PostAsJsonAsync("chat/completions", payload, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var choices = json.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0) return string.Empty;
        return choices[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
    }

    private static string EnsureTrailingSlash(string url) => url.EndsWith('/') ? url : url + "/";
}

/// <summary>Google Gemini via the Generative Language REST API. Supports Google Search grounding.</summary>
public sealed class GeminiChatModel : IGroundedChatModel
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _apiKey;
    private readonly double _temperature;

    public GeminiChatModel(string apiKey, string model, double temperature, int timeoutSeconds)
    {
        _apiKey = apiKey;
        _model = model;
        _temperature = temperature;
        _http = new HttpClient
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };
    }

    public string Name => $"gemini:{_model}";
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_apiKey);

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
    {
        var payload = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = userPrompt } } },
            },
            // thinkingBudget: 0 disables extended "thinking" tokens on reasoning-capable models
            // (Gemini 2.5+/3.x) — without it, a small maxOutputTokens (metadata calls, the startup/Test
            // kết nối health check) can be entirely consumed by invisible reasoning tokens, leaving no
            // visible answer at all.
            generationConfig = new { maxOutputTokens = maxTokens, temperature = _temperature, thinkingConfig = new { thinkingBudget = 0 } },
        };

        var url = $"v1beta/models/{_model}:generateContent?key={Uri.EscapeDataString(_apiKey)}";
        using var resp = await _http.PostAsJsonAsync(url, payload, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!json.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            return string.Empty;

        var sb = new StringBuilder();
        // TryGetProperty (not the throwing GetProperty) — a candidate can legitimately have no `content`
        // at all (e.g. finishReason SAFETY/RECITATION with nothing to say), which must degrade to an
        // empty reply rather than crash the caller.
        if (candidates[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("text", out var t)) sb.Append(t.GetString());
        return sb.ToString();
    }

    public async Task<GroundedResult> SearchGroundedAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
    {
        // Enable Google Search grounding (the `google_search` tool is the Gemini 2.x form).
        var payload = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = userPrompt } } },
            },
            tools = new object[] { new { google_search = new { } } },
            generationConfig = new { maxOutputTokens = maxTokens, temperature = _temperature },
        };

        var url = $"v1beta/models/{_model}:generateContent?key={Uri.EscapeDataString(_apiKey)}";
        using var resp = await _http.PostAsJsonAsync(url, payload, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!json.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            return new GroundedResult(string.Empty, Array.Empty<WebSource>());

        var candidate = candidates[0];

        var sb = new StringBuilder();
        if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("text", out var t)) sb.Append(t.GetString());

        var sources = new List<WebSource>();
        var seen = new HashSet<string>();
        if (candidate.TryGetProperty("groundingMetadata", out var gm) &&
            gm.TryGetProperty("groundingChunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in chunks.EnumerateArray())
            {
                if (!c.TryGetProperty("web", out var web)) continue;
                var uri = web.TryGetProperty("uri", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(uri) || !seen.Add(uri)) continue;
                var title = web.TryGetProperty("title", out var ti) ? ti.GetString() : null;
                sources.Add(new WebSource(string.IsNullOrWhiteSpace(title) ? uri! : title!, uri!));
            }
        }

        return new GroundedResult(sb.ToString(), sources);
    }
}

/// <summary>Anthropic Claude via the official Anthropic C# SDK.</summary>
public sealed class AnthropicChatModel : IChatModel
{
    private readonly AnthropicClient _client;
    private readonly string _model;

    public AnthropicChatModel(string apiKey, string model)
    {
        _model = model;
        IsAvailable = !string.IsNullOrWhiteSpace(apiKey);
        _client = new AnthropicClient { ApiKey = apiKey };
    }

    public string Name => $"anthropic:{_model}";
    public bool IsAvailable { get; }

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
    {
        var message = await _client.Messages.Create(new MessageCreateParams
        {
            Model = _model,
            MaxTokens = maxTokens,
            System = systemPrompt,
            Messages = [new() { Role = Role.User, Content = userPrompt }],
        });

        var sb = new StringBuilder();
        foreach (var text in message.Content.Select(b => b.Value).OfType<TextBlock>())
            sb.Append(text.Text);
        return sb.ToString();
    }
}
