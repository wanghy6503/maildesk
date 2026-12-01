namespace MailDesk.Presentation.Feedback;

/// <summary>通知的嚴重程度；數值越大越嚴重，通知列把越嚴重的排在越前面。</summary>
public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// 通知列上需要持續注意的一個狀態，例如離線或需要重新登入。
/// </summary>
/// <param name="Id">穩定的識別碼，代表「哪一個問題」；同一個問題重複發布時更新同一則，問題解決時以它移除。</param>
/// <param name="Severity">嚴重程度。</param>
/// <param name="Title">標題。</param>
/// <param name="Message">說明：發生什麼事、影響什麼、可以怎麼做。</param>
public sealed record Notification(string Id, NotificationSeverity Severity, string Title, string Message)
{
    /// <summary>最多兩個動作。</summary>
    public IReadOnlyList<FeedbackAction> Actions { get; init; } = [];

    /// <summary>使用者是否可以關閉。</summary>
    public bool IsDismissible { get; init; } = true;

    /// <summary>
    /// 使用者在這次執行中關閉過同一個識別碼的通知之後，這次發布是否仍要顯示。
    /// 預設不顯示：使用者已經表示知道了，同一個問題不應該一再打擾。
    /// </summary>
    public bool ShowAgainAfterDismissed { get; init; }
}
