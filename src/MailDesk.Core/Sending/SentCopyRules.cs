namespace MailDesk.Core.Sending;

/// <summary>寄件副本的步驟對一筆已接受的寄送發生的事件。</summary>
public enum SentCopyEvent
{
    /// <summary>等待的時間已到、帳號已連線，開始在寄件備份中核對（寫入核對中）。</summary>
    CheckStarted,

    /// <summary>核對在寄件備份中找到 Message-ID 完全相同的郵件（伺服器已自動保存，或結果不明的附加其實成功了）。</summary>
    Found,

    /// <summary>核對沒有找到：附加快照之前先寫入附加中。</summary>
    AppendStarted,

    /// <summary>APPEND 成功。</summary>
    Appended,

    /// <summary>APPEND 送出之後失去回覆（連線中斷、逾時、取消），或在附加中當機：重新連線後先核對。</summary>
    AppendOutcomeUnknown,

    /// <summary>伺服器明確拒絕（資料夾不存在、沒有權限、空間不足等），確定沒有附加；計入次數。</summary>
    ExplicitFailure,

    /// <summary>伺服器以帳號層級的原因拒絕 APPEND（例如暫時無法服務），確定沒有附加；不計入次數，回到等待由帳號的規則重試。</summary>
    AppendAbandoned,

    /// <summary>帳號沒有寄件備份資料夾，或快照的內容已不在：不重試，只能由使用者重試副本。</summary>
    CannotSave,

    /// <summary>使用者對失敗的寄件副本選擇重試副本。</summary>
    RetryCopy,
}

/// <summary>
/// 寄件副本狀態機的純邏輯：每個狀態可以接受的事件與結果、明確失敗的重試間隔、晚到的重複副本的期限。
/// 寄件副本的任何狀態都不改變提交的狀態，也不會再次提交；這裡只決定寄件副本自己的下一個狀態。
/// </summary>
public static class SentCopyRules
{
    /// <summary>自己附加的副本在這段時間內遇到伺服器晚到的、Message-ID 相同的副本時，刪除自己附加的那一份。</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromMinutes(10);

    // 第 1 到 3 次明確失敗之後的等待時間；第 4 次明確失敗（重試了三次仍失敗）時寄件副本失敗
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
    ];

    /// <summary>明確失敗之後自動重試的次數；再失敗一次時寄件副本失敗。</summary>
    public static int MaxRetries => RetryDelays.Length;

    /// <summary>
    /// 第 <paramref name="failures"/> 次明確失敗之後到下一次嘗試的等待時間：1、5、15 分鐘；超過重試次數時為 <see langword="null"/>（失敗）。
    /// </summary>
    /// <param name="failures">包含這一次的明確失敗次數，從 1 開始。</param>
    public static TimeSpan? RetryDelay(int failures)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);
        return failures <= RetryDelays.Length ? RetryDelays[failures - 1] : null;
    }

    /// <summary>
    /// 事件在目前的寄件副本狀態下的結果；不允許時為 <see langword="null"/>。
    /// </summary>
    /// <param name="current">目前的狀態。</param>
    /// <param name="copyEvent">事件。</param>
    /// <param name="failures">已經計入的明確失敗次數（不含這一次）；只有 <see cref="SentCopyEvent.ExplicitFailure"/> 用到。</param>
    public static SentCopyState? Decide(SentCopyState current, SentCopyEvent copyEvent, int failures = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(failures);
        return (current, copyEvent) switch
        {
            // 核對中當機之後重新開始核對：核對只讀取，重做沒有副作用
            (SentCopyState.Pending or SentCopyState.Checking, SentCopyEvent.CheckStarted) => SentCopyState.Checking,

            (SentCopyState.Checking or SentCopyState.OutcomeUnknown, SentCopyEvent.Found) => SentCopyState.Done,
            (SentCopyState.Checking or SentCopyState.OutcomeUnknown, SentCopyEvent.AppendStarted) => SentCopyState.Appending,

            (SentCopyState.Appending, SentCopyEvent.Appended) => SentCopyState.Done,
            (SentCopyState.Appending, SentCopyEvent.AppendOutcomeUnknown) => SentCopyState.OutcomeUnknown,
            (SentCopyState.Appending, SentCopyEvent.AppendAbandoned) => SentCopyState.Pending,

            // 明確失敗可以發生在核對（資料夾不存在、沒有權限）或附加（再加上空間不足）
            (SentCopyState.Checking or SentCopyState.OutcomeUnknown or SentCopyState.Appending, SentCopyEvent.ExplicitFailure) =>
                RetryDelay(failures + 1) is null ? SentCopyState.Failed : SentCopyState.Pending,

            (SentCopyState.Pending or SentCopyState.Checking or SentCopyState.OutcomeUnknown or SentCopyState.Appending, SentCopyEvent.CannotSave) => SentCopyState.Failed,

            (SentCopyState.Failed, SentCopyEvent.RetryCopy) => SentCopyState.Pending,

            _ => null,
        };
    }
}
