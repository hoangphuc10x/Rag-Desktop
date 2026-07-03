namespace Bind.Ingestion.Ai;

/// <summary>Configuration for the AI provider used to generate metadata.</summary>
public sealed class AiOptions
{
    /// <summary>One of: <c>local</c>, <c>openai</c>, <c>anthropic</c>, <c>gemini</c>, <c>none</c>.</summary>
    public string Provider { get; set; } = "local";

    /// <summary>
    /// Model id. For <c>local</c> (Ollama/LM Studio/llama.cpp) e.g. <c>qwen3:8b</c>.
    /// For <c>anthropic</c> use <c>claude-opus-4-8</c> (or <c>claude-haiku-4-5-20251001</c> for cheap high volume).
    /// For <c>openai</c> e.g. <c>gpt-4o-mini</c>. For <c>gemini</c> e.g. <c>gemini-2.0-flash</c>.
    /// </summary>
    public string Model { get; set; } = "qwen3:8b";

    /// <summary>API key. If empty, resolved from the provider's env var (ANTHROPIC_API_KEY / OPENAI_API_KEY / GEMINI_API_KEY).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Base URL for OpenAI-compatible endpoints. Default is Ollama's local server.</summary>
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";

    public int MaxTokens { get; set; } = 1024;
    public double Temperature { get; set; } = 0.2;
    public int TimeoutSeconds { get; set; } = 180;
}
