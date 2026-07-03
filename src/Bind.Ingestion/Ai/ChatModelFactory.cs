using System;
using Bind.Ingestion.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Ai;

/// <summary>Builds an <see cref="IChatModel"/> from <see cref="AiOptions"/>, resolving API keys from env vars.</summary>
public static class ChatModelFactory
{
    private const string OllamaDefaultBaseUrl = "http://localhost:11434/v1";

    public static IChatModel Create(AiOptions options, ILogger log)
    {
        var provider = (options.Provider ?? "none").Trim().ToLowerInvariant();

        switch (provider)
        {
            case "none" or "off" or "disabled" or "":
                return new NullChatModel();

            case "local" or "ollama" or "lmstudio" or "llamacpp":
            {
                var model = new OpenAiCompatibleChatModel(
                    "local", options.BaseUrl, options.ApiKey, options.Model, options.Temperature, options.TimeoutSeconds);
                log.LogInformation("AI: local OpenAI-compatible endpoint {Url} model {Model}", options.BaseUrl, options.Model);
                return model;
            }

            case "openai":
            {
                var key = ResolveKey(options.ApiKey, "OPENAI_API_KEY");
                if (string.IsNullOrWhiteSpace(key))
                {
                    log.LogWarning("AI: provider 'openai' selected but no API key (set OPENAI_API_KEY). Metadata AI disabled.");
                    return new NullChatModel();
                }
                var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl) || options.BaseUrl == OllamaDefaultBaseUrl
                    ? "https://api.openai.com/v1"
                    : options.BaseUrl;
                return new OpenAiCompatibleChatModel("openai", baseUrl, key, options.Model, options.Temperature, options.TimeoutSeconds);
            }

            case "anthropic" or "claude":
            {
                var key = ResolveKey(options.ApiKey, "ANTHROPIC_API_KEY");
                if (string.IsNullOrWhiteSpace(key))
                {
                    log.LogWarning("AI: provider 'anthropic' selected but no API key (set ANTHROPIC_API_KEY). Metadata AI disabled.");
                    return new NullChatModel();
                }
                return new AnthropicChatModel(key, options.Model);
            }

            case "gemini" or "google":
            {
                var key = ResolveKey(options.ApiKey, "GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
                if (string.IsNullOrWhiteSpace(key))
                {
                    log.LogWarning("AI: provider 'gemini' selected but no API key (set GEMINI_API_KEY). Metadata AI disabled.");
                    return new NullChatModel();
                }
                return new GeminiChatModel(key, options.Model, options.Temperature, options.TimeoutSeconds);
            }

            default:
                log.LogWarning("AI: unknown provider '{Provider}'. Metadata AI disabled.", provider);
                return new NullChatModel();
        }
    }

    private static string? ResolveKey(string? configured, string envVar) =>
        !string.IsNullOrWhiteSpace(configured) ? configured : Environment.GetEnvironmentVariable(envVar);
}
