using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Models;

namespace Bind.Ingestion.Abstractions;

/// <summary>Extracts content from a specific family of source files.</summary>
public interface IDocumentExtractor
{
    /// <summary>Lower-cased file extensions (including the dot) this extractor handles.</summary>
    string[] SupportedExtensions { get; }

    Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct);
}

/// <summary>A chat/instruct model used for metadata generation. Backed by a local or cloud provider.</summary>
public interface IChatModel
{
    /// <summary>Human-readable identifier, e.g. "local:qwen3:8b" or "anthropic:claude-opus-4-8".</summary>
    string Name { get; }

    /// <summary>False when the provider is not configured (no key / disabled). Callers should degrade gracefully.</summary>
    bool IsAvailable { get; }

    /// <summary>Single-shot completion. Returns the assistant's text.</summary>
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct);
}

/// <summary>A web page cited by a web-grounded answer.</summary>
public sealed record WebSource(string Title, string Url);

/// <summary>A model answer plus the web sources it was grounded on.</summary>
public sealed record GroundedResult(string Answer, System.Collections.Generic.IReadOnlyList<WebSource> Sources);

/// <summary>
/// Optional capability for models that can search the public web and return grounded citations
/// (e.g. Gemini + Google Search grounding). Implemented only by providers that support it.
/// </summary>
public interface IGroundedChatModel : IChatModel
{
    /// <summary>Answer using live web search; returns the text and the web pages it drew on.</summary>
    Task<GroundedResult> SearchGroundedAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct);
}

/// <summary>Optional vision model that describes an image (local Florence-2 or a cloud vision model).</summary>
public interface IImageCaptioner
{
    bool IsAvailable { get; }
    Task<string?> CaptionAsync(byte[] imageBytes, string mimeType, CancellationToken ct);
}

/// <summary>Optical character recognition for scanned pages / image regions.</summary>
public interface IOcrEngine
{
    bool IsAvailable { get; }
    Task<string> RecognizeAsync(byte[] imageBytes, string languages, CancellationToken ct);
}

/// <summary>Populates <see cref="DocumentMetadata"/> from an extracted document.</summary>
public interface IMetadataEnricher
{
    Task EnrichAsync(ExtractedDocument doc, DocumentMetadata metadata, string markdownPreview, CancellationToken ct);
}
