using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Snooze;

/// <summary>討論串的稍後處理狀態。</summary>
public enum SnoozeState
{
    /// <summary>稍後處理中：從收件匣與統一收件匣的清單與計數中隱藏，等待喚回。</summary>
    Snoozed,

    /// <summary>已喚回：回到收件匣；在使用者開啟之前以喚回時間排序。</summary>
    Woken,
}

/// <summary>喚回的原因。</summary>
public enum SnoozeWakeReason
{
    /// <summary>喚回時間到了，應用程式正在執行。</summary>
    Due,

    /// <summary>睡眠或關機跨過了喚回時間，在啟動或恢復時才喚回（延遲喚回）。</summary>
    Late,

    /// <summary>稍後處理期間收到別人（寄件者不是帳號的任何身分）的新郵件，提早喚回。</summary>
    Reply,
}

/// <summary>一個討論串的稍後處理紀錄。</summary>
/// <param name="Thread">討論串。</param>
/// <param name="Account">討論串所屬的帳號。</param>
/// <param name="State">狀態。</param>
/// <param name="WakeAt">使用者選擇的喚回時間；已喚回時仍是原定的時間（延遲喚回時早於 <paramref name="WokenAt"/>）。</param>
/// <param name="SnoozedAt">最近一次稍後處理的時間。</param>
/// <param name="WakeReason">喚回的原因；稍後處理中為 <see langword="null"/>。</param>
/// <param name="WokenAt">喚回的時間；稍後處理中為 <see langword="null"/>。</param>
/// <param name="OrderedAt">
/// 已喚回、使用者還沒開啟時，討論串在收件匣與統一收件匣中的排序時間（喚回的時刻）；稍後處理中或已開啟之後為 <see langword="null"/>。
/// </param>
public sealed record ThreadSnooze(
    ThreadId Thread,
    AccountId Account,
    SnoozeState State,
    DateTimeOffset WakeAt,
    DateTimeOffset SnoozedAt,
    SnoozeWakeReason? WakeReason,
    DateTimeOffset? WokenAt,
    DateTimeOffset? OrderedAt)
{
    /// <summary>稍後處理中。</summary>
    public bool IsSnoozed => State == SnoozeState.Snoozed;
}

/// <summary>一個討論串在一次稍後處理或取消之前的狀態，復原時以它還原。</summary>
/// <param name="Thread">討論串。</param>
/// <param name="Previous">之前的紀錄；之前沒有任何稍後處理的紀錄時為 <see langword="null"/>。</param>
public sealed record SnoozeRestore(ThreadId Thread, ThreadSnooze? Previous);

/// <summary>一次稍後處理或取消稍後處理的結果；把它交給 <see cref="ISnoozeService.UndoAsync"/> 就能復原。</summary>
/// <param name="Changed">狀態改變了的討論串，依呼叫端給的順序。是空的時沒有任何改變，不需要提供復原。</param>
/// <param name="Restores">每個改變了的討論串之前的狀態，與 <paramref name="Changed"/> 同樣的順序。</param>
public sealed record SnoozeChange(IReadOnlyList<ThreadId> Changed, IReadOnlyList<SnoozeRestore> Restores);

/// <summary>稍後處理的狀態改變了的討論串。</summary>
/// <param name="threads">討論串。</param>
public sealed class SnoozeChangedEventArgs(IReadOnlyList<ThreadId> threads) : EventArgs
{
    public IReadOnlyList<ThreadId> Threads { get; } = threads;
}

/// <summary>
/// 稍後處理：只存在這台電腦的本機狀態，不送出任何伺服器命令，伺服器上的郵件與成員關係都不改變。
/// 稍後處理中的討論串從收件匣與統一收件匣的清單與計數中隱藏，仍出現在「稍後處理」檢視、所有郵件與搜尋中。
/// 喚回（到期、睡眠或關機後的延遲喚回、收到別人的新郵件）時以操作日誌標為未讀，並在使用者開啟之前以喚回時間排序。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface ISnoozeService
{
    /// <summary>
    /// 討論串的稍後處理狀態改變之後引發（使用者的操作、復原、喚回、開啟後清除排序），在提交寫入的那個執行緒上；
    /// 介面要自行轉到介面執行緒。
    /// </summary>
    event EventHandler<SnoozeChangedEventArgs>? Changed;

    /// <summary>收到別人的新郵件時提早喚回；預設開啟，保存在設定中。</summary>
    bool WakesOnReply { get; }

    /// <summary>改變 <see cref="WakesOnReply"/> 並立即保存；只影響之後才寫入的郵件。</summary>
    /// <exception cref="IOException">設定無法保存；設定維持原狀。</exception>
    void SetWakesOnReply(bool value);

    /// <summary>
    /// 稍後處理討論串到 <paramref name="wakeAt"/>：在一個寫入交易中記錄狀態並為每個討論串建立一個喚回排程
    /// （已在稍後處理中的改為新的時間，舊的排程取消；已喚回的重新稍後處理）。已不存在的討論串略過。
    /// </summary>
    /// <param name="threads">作用對象，依清單順序。</param>
    /// <param name="wakeAt">喚回時間；必須晚於現在。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>改變了的討論串與它們之前的狀態。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="wakeAt"/> 不晚於現在；沒有寫入。</exception>
    Task<SnoozeChange> SnoozeAsync(IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt, CancellationToken cancellationToken);

    /// <summary>
    /// 取消稍後處理：稍後處理中的討論串回到收件匣，喚回排程取消；不標為未讀，也不以喚回時間排序。
    /// 不在稍後處理中的討論串略過。
    /// </summary>
    /// <param name="threads">作用對象，依清單順序。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>改變了的討論串與它們之前的狀態。</returns>
    Task<SnoozeChange> UnsnoozeAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken);

    /// <summary>
    /// 復原一次稍後處理或取消：把每個討論串還原成那次改變之前的狀態（含喚回排程），只改本機狀態。
    /// 討論串之後已不存在時略過；之前的喚回時間已經過去時，還原的稍後處理會立即被喚回。
    /// </summary>
    /// <param name="change"><see cref="SnoozeAsync"/> 或 <see cref="UnsnoozeAsync"/> 的結果。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    Task UndoAsync(SnoozeChange change, CancellationToken cancellationToken);

    /// <summary>討論串的稍後處理紀錄；從來沒有稍後處理過、或討論串不存在時為 <see langword="null"/>。</summary>
    Task<ThreadSnooze?> GetAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>
    /// 使用者開啟了已喚回的討論串：清除喚回的排序，討論串回到它依最後一封郵件的時間所在的位置。
    /// 討論串不是已喚回、或已經清除時不做任何事。
    /// </summary>
    Task ClearWakeOrderAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>
    /// 延遲喚回（<see cref="SnoozeWakeReason.Late"/>）而使用者還沒開啟的討論串（仍以喚回時刻排序），依喚回的時間由新到舊；
    /// 已不存在的討論串不列出。開啟之後（<see cref="ClearWakeOrderAsync"/>）或再次稍後處理時就不再列出。
    /// </summary>
    Task<IReadOnlyList<ThreadSnooze>> ListLateWakesAsync(CancellationToken cancellationToken);
}
