using System.Text.Json;
using System.Text.Json.Serialization;
using Bind.Ingestion.Ai;
using Bind.Rag;

namespace Bind.Ingestion.Desktop;

/// <summary>
/// Runtime configuration chosen by the user in the first-run Setup screen. Persisted OUTSIDE the app
/// bundle (which ships a read-only appsettings.json that a Velopack update replaces), so the choice
/// survives updates. Overlaid onto the base options at startup by <see cref="SettingsStore.ApplyTo"/>.
/// </summary>
public sealed class UserSettings
{
    /// <summary>False until the user completes Setup — the UI shows the Setup screen while false.</summary>
    public bool Configured { get; set; }

    /// <summary>"local" (Ollama, offline) or "cloud" (Gemini free tier).</summary>
    public string Mode { get; set; } = "local";

    // ---- chat model (maps onto AiOptions) ----
    public string ChatProvider { get; set; } = "local";
    public string ChatModel { get; set; } = "qwen2.5:3b";
    public string ChatBaseUrl { get; set; } = "http://localhost:11434/v1";

    // ---- embeddings (maps onto RagOptions.Embeddings) ----
    public string EmbeddingProvider { get; set; } = "local";
    public string EmbeddingModel { get; set; } = "bge-m3";
    public string EmbeddingBaseUrl { get; set; } = "http://localhost:11434/v1";
    public int EmbeddingDimensions { get; set; } = 1024;

    /// <summary>Shared API key for cloud providers (Gemini). Null for local mode.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>Loads/saves <see cref="UserSettings"/> as JSON under the OS user-config directory.</summary>
public static class SettingsStore
{
    private const string GeminiOpenAiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// <c>~/Library/Application Support/BIND/settings.json</c> on macOS, <c>~/.config/BIND/settings.json</c> on Linux,
    /// <c>%APPDATA%\BIND\settings.json</c> on Windows.
    /// </summary>
    public static string Path
    {
        get
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIND");
            return System.IO.Path.Combine(dir, "settings.json");
        }
    }

    public static UserSettings? Load()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(Path), Json);
        }
        catch { return null; }
    }

    public static void Save(UserSettings s)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(s, Json));
    }

    /// <summary>Overlays the persisted settings onto the base options loaded from appsettings.json.</summary>
    public static void ApplyTo(UserSettings s, AiOptions ai, RagOptions rag)
    {
        ai.Provider = s.ChatProvider;
        ai.Model = s.ChatModel;
        ai.BaseUrl = s.ChatBaseUrl;
        ai.ApiKey = string.IsNullOrWhiteSpace(s.ApiKey) ? ai.ApiKey : s.ApiKey;

        rag.Embeddings.Provider = s.EmbeddingProvider;
        rag.Embeddings.Model = s.EmbeddingModel;
        rag.Embeddings.BaseUrl = s.EmbeddingBaseUrl;
        rag.Embeddings.Dimensions = s.EmbeddingDimensions;
        rag.Embeddings.ApiKey = string.IsNullOrWhiteSpace(s.ApiKey) ? rag.Embeddings.ApiKey : s.ApiKey;
    }

    /// <summary>
    /// Builds a <see cref="UserSettings"/> from the raw Setup form. For cloud (Gemini) mode this wires
    /// native Gemini chat plus embeddings through Gemini's OpenAI-compatible endpoint (text-embedding-004, 768d).
    /// </summary>
    public static UserSettings FromRequest(string mode, string? provider, string? model, string? apiKey)
    {
        mode = (mode ?? "local").Trim().ToLowerInvariant();
        if (mode == "cloud")
        {
            return new UserSettings
            {
                Configured = true,
                Mode = "cloud",
                ChatProvider = "gemini",
                ChatModel = string.IsNullOrWhiteSpace(model) ? "gemini-2.0-flash" : model!.Trim(),
                ChatBaseUrl = "https://generativelanguage.googleapis.com/v1beta/",
                EmbeddingProvider = "openai", // OpenAI-compatible client pointed at Gemini
                EmbeddingModel = "text-embedding-004",
                EmbeddingBaseUrl = GeminiOpenAiBaseUrl,
                EmbeddingDimensions = 768,
                ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey!.Trim(),
            };
        }

        // local (Ollama)
        return new UserSettings
        {
            Configured = true,
            Mode = "local",
            ChatProvider = "local",
            ChatModel = string.IsNullOrWhiteSpace(model) ? "qwen2.5:3b" : model!.Trim(),
            ChatBaseUrl = "http://localhost:11434/v1",
            EmbeddingProvider = "local",
            EmbeddingModel = "bge-m3",
            EmbeddingBaseUrl = "http://localhost:11434/v1",
            EmbeddingDimensions = 1024,
            ApiKey = null,
        };
    }

    /// <summary>True when the two settings would index vectors of a different shape (⇒ store must be reset).</summary>
    public static bool EmbeddingsDiffer(UserSettings? a, UserSettings b) =>
        a is null || a.EmbeddingModel != b.EmbeddingModel || a.EmbeddingDimensions != b.EmbeddingDimensions;
}
