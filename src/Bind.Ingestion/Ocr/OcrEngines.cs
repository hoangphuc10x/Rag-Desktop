using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Bind.Ingestion.Util;
using Microsoft.Extensions.Logging;

namespace Bind.Ingestion.Ocr;

/// <summary>No-op OCR engine used when OCR is disabled or tesseract is unavailable.</summary>
public sealed class NullOcrEngine : IOcrEngine
{
    public bool IsAvailable => false;
    public Task<string> RecognizeAsync(byte[] imageBytes, string languages, CancellationToken ct) =>
        Task.FromResult(string.Empty);
}

/// <summary>
/// OCR via the Tesseract 5 command-line tool. Cross-platform (install with <c>brew install tesseract
/// tesseract-lang</c> on macOS). Vietnamese requires the <c>vie</c> traineddata.
/// </summary>
public sealed class TesseractCliOcrEngine : IOcrEngine
{
    private readonly ILogger _log;
    private readonly Lazy<bool> _available;

    public TesseractCliOcrEngine(ILogger log)
    {
        _log = log;
        _available = new Lazy<bool>(() => ProcessRunner.IsOnPath("tesseract"));
    }

    public bool IsAvailable => _available.Value;

    public async Task<string> RecognizeAsync(byte[] imageBytes, string languages, CancellationToken ct)
    {
        if (!IsAvailable || imageBytes.Length == 0) return string.Empty;

        var tmpImage = Path.Combine(Path.GetTempPath(), $"bind-ocr-{Guid.NewGuid():N}.img");
        try
        {
            await File.WriteAllBytesAsync(tmpImage, imageBytes, ct);
            // "stdout" tells tesseract to write recognized text to standard output.
            var result = await ProcessRunner.RunAsync(
                "tesseract",
                new[] { tmpImage, "stdout", "-l", languages },
                timeoutMs: 60_000,
                ct: ct);

            if (!result.Success)
            {
                _log.LogDebug("tesseract exited {Code}: {Err}", result.ExitCode, result.StdErr.Trim());
                return string.Empty;
            }
            return result.StdOut.Trim();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "OCR failed.");
            return string.Empty;
        }
        finally
        {
            try { File.Delete(tmpImage); } catch { /* ignore */ }
        }
    }
}
