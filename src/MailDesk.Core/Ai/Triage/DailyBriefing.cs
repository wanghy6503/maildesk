using MailDesk.Core.Ai.Reading;

namespace MailDesk.Core.Ai.Triage;

/// <summary>
/// 建構完成、可以預覽與執行的每日簡報。預覽與執行使用同一個物件：<see cref="Preview"/> 的段落就是 <see cref="Definition"/> 的段落。
/// </summary>
public sealed record DailyBriefingRequest
{
    /// <summary>簡報的當地日期。</summary>
    public required DateOnly Day { get; init; }

    /// <summary>送出的重點數。</summary>
    public required int Highlights { get; init; }

    /// <summary>輸出的語言。</summary>
    public required AiOutputLanguage Language { get; init; }

    /// <summary>交給閘道的任務定義：只有重點（不含任何內文），沒有郵件來源，所以不寫入結果快取。</summary>
    public required AiTaskDefinition Definition { get; init; }

    /// <summary>送出前的檢視。</summary>
    public required AiRequestPreview Preview { get; init; }
}

/// <summary>每日簡報無法建構的原因。</summary>
public enum DailyBriefingProblem
{
    /// <summary>今天還沒有任何重點（智慧整理沒有啟用、或今天還沒有處理任何郵件）。</summary>
    NoHighlights,
}

/// <summary>每日簡報無法建構。訊息只含原因。</summary>
public sealed class DailyBriefingException(DailyBriefingProblem problem)
    : Exception($"The daily briefing could not be prepared ({problem}).")
{
    public DailyBriefingProblem Problem { get; } = problem;
}

/// <summary>
/// 每日簡報：使用者按下時，以今天（當地日曆）智慧整理已有的重點彙整一次。<b>只送重點與它是否需要處理，不送任何內文、
/// 寄件者或主旨</b>。結果是受限的 Markdown（不可信的模型文字）。所有成員都可以從任何執行緒呼叫。
/// </summary>
public interface IDailyBriefing
{
    /// <summary>以今天的重點建構簡報的請求（不送出）。</summary>
    /// <exception cref="AiGatewayException">AI 尚未設定（<see cref="AiFailureReason.NotConfigured"/>）。</exception>
    /// <exception cref="DailyBriefingException">今天沒有任何重點。</exception>
    Task<DailyBriefingRequest> PrepareAsync(AiOutputLanguage language, CancellationToken cancellationToken);

    /// <summary>
    /// 把 <see cref="DailyBriefingRequest.Definition"/> 交給閘道（互動優先級）。設定、同意與預算的問題不擲出例外，
    /// 而是讓任務以對應的原因失敗（與閘道相同）。
    /// </summary>
    Task<IAiTask> StartAsync(DailyBriefingRequest request, CancellationToken cancellationToken);
}
