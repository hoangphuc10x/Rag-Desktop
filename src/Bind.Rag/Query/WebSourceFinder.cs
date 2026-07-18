using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bind.Ingestion.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bind.Rag.Query;

/// <summary>Where a passage's information appears to originate on the public web.</summary>
public sealed record WebSourceResult(
    bool Available,
    string Answer,
    IReadOnlyList<WebSource> Sources,
    string? Note);

/// <summary>
/// Traces where the information in a passage originally comes from on the public web, using a
/// web-grounded model (Gemini + Google Search). Only available when the configured chat model
/// supports grounding; otherwise reports the feature as unavailable.
/// </summary>
public sealed class WebSourceFinder
{
    private const string SystemPrompt =
        "You help trace where a piece of information originally comes from on the public web. " +
        "Use web search to find the primary or original sources (news articles, papers, official pages, " +
        "reports) for the claims in the passage. Briefly state what you found and how confident you are, " +
        "then rely on the attached search citations for the links. Reply in the same language as the passage. " +
        "If you cannot find a credible source, say so honestly.";

    private readonly IChatModel _chat;
    private readonly int _maxTokens;
    private readonly ILogger _log;

    public WebSourceFinder(IChatModel chat, int maxTokens, ILogger log)
    {
        _chat = chat;
        _maxTokens = maxTokens;
        _log = log;
    }

    /// <summary>True when the current model can search the web (Gemini cloud mode).</summary>
    public bool Available => _chat is IGroundedChatModel { IsAvailable: true };

    public async Task<WebSourceResult> FindAsync(string passage, CancellationToken ct)
    {
        if (_chat is not IGroundedChatModel grounded || !grounded.IsAvailable)
            return new WebSourceResult(false, "", Array.Empty<WebSource>(),
                "Tính năng tìm nguồn trên Internet cần chế độ Gemini (Cloud). Hãy vào Cài đặt để bật.");

        var text = passage.Trim();
        if (text.Length == 0)
            return new WebSourceResult(true, "", Array.Empty<WebSource>(), "Chưa có nội dung để tra cứu.");

        try
        {
            var result = await grounded.SearchGroundedAsync(SystemPrompt, "PASSAGE:\n" + text, _maxTokens, ct);
            var note = result.Sources.Count == 0 ? "Không tìm thấy nguồn web rõ ràng cho đoạn này." : null;
            return new WebSourceResult(true, result.Answer.Trim(), result.Sources, note);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("Web source lookup failed: {Msg}", ex.Message);
            return new WebSourceResult(true, "", Array.Empty<WebSource>(),
                $"Lỗi khi tra cứu nguồn ({ex.Message}). Gemini free có giới hạn số lượt/ngày — thử lại sau.");
        }
    }
}
