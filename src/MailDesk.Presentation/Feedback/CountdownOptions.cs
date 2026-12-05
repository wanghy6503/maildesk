namespace MailDesk.Presentation.Feedback;

/// <summary>倒數通知的文字與結束方式；沒有指定的文字使用一般的倒數文字。</summary>
public sealed record CountdownOptions
{
    /// <summary>「立即執行」按鈕的文字。</summary>
    public string? RunNowLabel { get; init; }

    /// <summary>「取消」按鈕的文字。</summary>
    public string? CancelLabel { get; init; }

    /// <summary>剩餘秒數的顯示文字的格式（<c>{0}</c> 是秒數），例如「{0} 秒後寄出」。</summary>
    public string? RemainingFormat { get; init; }

    /// <summary>開始時朗讀一次的完整文字。</summary>
    public string? Announcement { get; init; }

    /// <summary>
    /// 歸零時以 <see cref="CountdownOutcome.Elapsed"/> 結束並消失（預設）。為否時停在零秒，直到使用者取消、立即執行，
    /// 或發起者以 <see cref="Countdown.Close"/> 關閉——結束的時刻由發起者等待的服務決定，不由這裡的計時決定。
    /// </summary>
    public bool ClosesWhenElapsed { get; init; } = true;
}
