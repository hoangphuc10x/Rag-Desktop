using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Models;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Extraction;

/// <summary>
/// Extracts PDFs by delegating to the external Python <c>marker-pdf</c> service, which produces
/// high-quality Markdown (layout, tables, equations, figures). Falls back to the in-process
/// <see cref="PdfExtractor"/> when the service is unreachable and <see cref="MarkerOptions.FallbackToPdfPig"/> is set.
/// </summary>
public sealed class MarkerPdfExtractor : IDocumentExtractor, IDisposable
{
    private readonly MarkerOptions _options;
    private readonly IDocumentExtractor _fallback;
    private readonly ILogger _log;
    private readonly HttpClient _http;

    public MarkerPdfExtractor(MarkerOptions options, IDocumentExtractor fallback, ILogger log, HttpClient? http = null)
    {
        _options = options;
        _fallback = fallback;
        _log = log;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(30, options.TimeoutSeconds)) };
        if (_http.BaseAddress is null)
            _http.BaseAddress = new Uri(EnsureTrailingSlash(options.BaseUrl));
    }

    public string[] SupportedExtensions => new[] { ".pdf" };

    public async Task<ExtractedDocument> ExtractAsync(string path, IngestionOptions options, CancellationToken ct)
    {
        try
        {
            return await ExtractViaServiceAsync(path, ct);
        }
        catch (Exception ex) when (_options.FallbackToPdfPig && ex is not OperationCanceledException)
        {
            _log.LogWarning("Marker service failed for {File} ({Msg}); falling back to PdfPig.",
                Path.GetFileName(path), ex.Message);
            return await _fallback.ExtractAsync(path, options, ct);
        }
    }

    private async Task<ExtractedDocument> ExtractViaServiceAsync(string path, CancellationToken ct)
    {
        using var content = new MultipartFormDataContent();
        await using var fs = File.OpenRead(path);
        var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        content.Add(fileContent, "file", Path.GetFileName(path));

        using var resp = await _http.PostAsync("convert", content, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await SafeReadAsync(resp, ct);
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} from Marker: {body}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return BuildDocument(path, json.RootElement);
    }

    private ExtractedDocument BuildDocument(string path, JsonElement root)
    {
        var doc = new ExtractedDocument
        {
            SourcePath = path,
            SourceFileName = Path.GetFileName(path),
            Extension = ".pdf",
        };

        var markdown = root.TryGetProperty("markdown", out var md) ? md.GetString() ?? string.Empty : string.Empty;
        if (!string.IsNullOrWhiteSpace(markdown))
            doc.Blocks.Add(DocumentBlock.Raw(markdown));

        // Images: { "name": "<base64 PNG>" } — staged as inline media so the pipeline's
        // PersistMedia writes them to <slug>_assets/ and rewrites references in the Markdown.
        if (root.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object)
        {
            foreach (var img in images.EnumerateObject())
            {
                var b64 = img.Value.GetString();
                if (string.IsNullOrEmpty(b64)) continue;
                try { doc.InlineMedia[img.Name] = Convert.FromBase64String(b64); }
                catch (FormatException ex) { _log.LogDebug(ex, "Bad base64 image {Name} from Marker.", img.Name); }
            }
        }

        if (root.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object &&
            meta.TryGetProperty("page_count", out var pc) && pc.ValueKind == JsonValueKind.Number)
        {
            doc.PageCount = pc.GetInt32();
        }

        return doc;
    }

    /// <summary>Quick liveness probe for the status endpoint. Never throws.</summary>
    public static async Task<bool> PingAsync(string baseUrl, TimeSpan timeout)
    {
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(EnsureTrailingSlash(baseUrl)), Timeout = timeout };
            using var resp = await http.GetAsync("health");
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static async Task<string> SafeReadAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return await resp.Content.ReadAsStringAsync(ct); } catch { return string.Empty; }
    }

    private static string EnsureTrailingSlash(string url) => url.EndsWith('/') ? url : url + "/";

    public void Dispose() => _http.Dispose();
}
