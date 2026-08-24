using System.Text.Json;
using System.Text.Json.Serialization;
using Bind.Ingestion.Ai;
using Bind.Rag;

namespace Bind.Ingestion.Desktop;

/// <summary>
/// Runtime provider choice made by the user in the Settings panel (Local Ollama vs Gemini free-tier
/// cloud key). Persisted OUTSIDE the app bundle so it survives updates/reinstalls, and overlaid onto
/// the base <c>appsettings.json</c> options at startup by <see cref="SettingsStore.ApplyTo"/>.
/// </summary>
public sealed class UserSettings
{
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

    /// <summary>Shared API key for cloud providers (Gemini). Null in local mode.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Independent Gemini key used ONLY to power web-grounded "Tìm nguồn web" while <see cref="Mode"/>
    /// is "local" — lets Local (Ollama) stay the chat/embeddings model while Gemini runs alongside it
    /// just for that one feature, without switching the whole app to Cloud mode. Ignored when Mode is
    /// already "cloud" (the main Gemini chat model is already grounded, see Program.cs).
    /// </summary>
    public string? GroundingApiKey { get; set; }
}

/// <summary>Loads/saves <see cref="UserSettings"/> as JSON under the OS user-config directory.</summary>
public static class SettingsStore
{
    // Gemini exposes an OpenAI-compatible endpoint, so the existing OpenAI-compatible chat/embedding
    // clients can talk to it directly — no separate Gemini embedding client needed.
    private const string GeminiOpenAiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/";
    /// <summary>Default Gemini chat model — also reused by Program.cs for the grounding-only client and the test-connection endpoint.</summary>
    public const string GeminiChatModelDefault = "gemini-3.7-flash";
    // text-embedding-004 was retired by Google on 2026-01-14 in favor of gemini-embedding-001 (native
    // output 3072d, MRL-truncatable). Kept at 768d here — a supported truncation point — via the
    // `dimensions` request field OpenAiCompatibleEmbeddingModel sends for "openai"-labeled endpoints,
    // so the existing 768d contract (sqlite-vec column width, docs) doesn't need to change.
    private const string GeminiEmbeddingModel = "gemini-embedding-001";
    private const int GeminiEmbeddingDimensions = 768;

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
    /// native Gemini chat plus embeddings through Gemini's OpenAI-compatible endpoint (gemini-embedding-001, truncated to 768d).
    /// An empty <paramref name="apiKey"/> keeps <paramref name="prev"/>'s key (the UI leaves the field blank
    /// to mean "unchanged"). <see cref="UserSettings.GroundingApiKey"/> always carries over from
    /// <paramref name="prev"/> here — it's independent of Mode and merged separately by the caller.
    /// </summary>
    public static UserSettings FromRequest(string mode, string? chatModel, string? apiKey, UserSettings? prev)
    {
        mode = (mode ?? "local").Trim().ToLowerInvariant();
        if (mode == "cloud")
        {
            return new UserSettings
            {
                Mode = "cloud",
                ChatProvider = "gemini",
                ChatModel = string.IsNullOrWhiteSpace(chatModel) ? GeminiChatModelDefault : chatModel!.Trim(),
                ChatBaseUrl = GeminiOpenAiBaseUrl,
                EmbeddingProvider = "openai",
                EmbeddingModel = GeminiEmbeddingModel,
                EmbeddingBaseUrl = GeminiOpenAiBaseUrl,
                EmbeddingDimensions = GeminiEmbeddingDimensions,
                ApiKey = string.IsNullOrWhiteSpace(apiKey) ? prev?.ApiKey : apiKey!.Trim(),
                GroundingApiKey = prev?.GroundingApiKey,
            };
        }

        return new UserSettings
        {
            Mode = "local",
            ChatProvider = "local",
            ChatModel = "qwen2.5:3b",
            ChatBaseUrl = "http://localhost:11434/v1",
            EmbeddingProvider = "local",
            EmbeddingModel = "bge-m3",
            EmbeddingBaseUrl = "http://localhost:11434/v1",
            EmbeddingDimensions = 1024,
            ApiKey = null,
            GroundingApiKey = prev?.GroundingApiKey,
        };
    }

    /// <summary>True when switching between <paramref name="prev"/> and <paramref name="next"/> changes the
    /// embedding model/dimensions — existing vectors become incompatible and the store must be reset.</summary>
    public static bool EmbeddingsDiffer(UserSettings? prev, UserSettings next)
    {
        if (prev is null) return false;
        return prev.EmbeddingProvider != next.EmbeddingProvider
            || prev.EmbeddingModel != next.EmbeddingModel
            || prev.EmbeddingDimensions != next.EmbeddingDimensions;
    }
}
