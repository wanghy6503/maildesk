using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reminders;

/// <summary>未回覆提醒的識別碼。</summary>
public readonly record struct ReminderId(long Value);

/// <summary>提醒的狀態。只有等待與已觸發的提醒是有效的；已回覆的紀錄保留到同一個討論串設定下一個提醒。</summary>
public enum ReminderState
{
    /// <summary>等待期限；有一個等待中的期限排程。</summary>
    Pending,

    /// <summary>期限到了而沒有回覆：出現在「提醒」檢視的最上方，未看過時計入需要處理。</summary>
    Fired,

    /// <summary>討論串收到別人在自己那封郵件之後的郵件，提醒自動取消。</summary>
    Replied,
}

/// <summary>一個討論串的未回覆提醒。</summary>
/// <param name="Id">提醒。</param>
/// <param name="Thread">討論串。</param>
/// <param name="Account">討論串所屬的帳號。</param>
/// <param name="MessageId">自己寄出的那封郵件的 Message-ID（不含角括號）；「之後的回覆」以它為起點。</param>
/// <param name="DueAt">期限。</param>
/// <param name="State">狀態。</param>
/// <param name="FiredAt">觸發的時間；還沒觸發時為 <see langword="null"/>。觸發之後才收到回覆時保留。</param>
/// <param name="IsSeen">使用者按了「已看過」：不再計入需要處理，也不再以觸發時間排序。</param>
/// <param name="OrderedAt">
/// 已觸發、使用者還沒開啟也還沒按「已看過」時，討論串在收件匣與統一收件匣中的排序時間（觸發的時刻）；其他時候為 <see langword="null"/>。
/// </param>
public sealed record ThreadReminder(
    ReminderId Id,
    ThreadId Thread,
    AccountId Account,
    string MessageId,
    DateTimeOffset DueAt,
    ReminderState State,
    DateTimeOffset? FiredAt,
    bool IsSeen,
    DateTimeOffset? OrderedAt)
{
    /// <summary>有效：等待中或已觸發。</summary>
    public bool IsActive => State is ReminderState.Pending or ReminderState.Fired;

    /// <summary>已觸發而未看過：計入標題列的需要處理。</summary>
    public bool NeedsAttention => State == ReminderState.Fired && !IsSeen;
}

/// <summary>撰寫時「若沒有回覆就提醒我」的期限。</summary>
/// <remarks>兩種形式恰好一種：寄出之後經過一段時間（預設的選項），或使用者自訂的時間。</remarks>
public sealed record ReminderRequest
{
    private ReminderRequest(TimeSpan? delay, DateTimeOffset? dueAt)
    {
        Delay = delay;
        DueAt = dueAt;
    }

    /// <summary>寄送被伺服器接受之後經過的時間；自訂的時間時為 <see langword="null"/>。</summary>
    public TimeSpan? Delay { get; }

    /// <summary>自訂的期限；以經過的時間指定時為 <see langword="null"/>。</summary>
    public DateTimeOffset? DueAt { get; }

    /// <summary>寄送被接受之後經過 <paramref name="delay"/> 提醒。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delay"/> 不是正的。</exception>
    public static ReminderRequest After(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
        return new ReminderRequest(delay, null);
    }

    /// <summary>在 <paramref name="dueAt"/> 提醒（自訂的時間）。延後寄送晚於這個時間時，寄出之後立即觸發（仍會先檢查有沒有回覆）。</summary>
    public static ReminderRequest At(DateTimeOffset dueAt) => new(null, dueAt);

    /// <summary>以寄送被接受的時間算出的期限。</summary>
    public DateTimeOffset DueAfter(DateTimeOffset acceptedAt) => DueAt ?? acceptedAt + Delay!.Value;
}

/// <summary>對討論串設定提醒的結果。</summary>
public enum ReminderSetStatus
{
    /// <summary>已設定（取代了同一個討論串原本的提醒）。</summary>
    Set,

    /// <summary>討論串最後一封可見的郵件不是自己（帳號或它的任何寄件身分）寄出的，或沒有 Message-ID；沒有寫入。</summary>
    NotFromMe,

    /// <summary>討論串已不存在；沒有寫入。</summary>
    NotFound,
}

/// <summary>提醒改變了的討論串。</summary>
/// <param name="threads">討論串。</param>
public sealed class ReminderChangedEventArgs(IReadOnlyList<ThreadId> threads) : EventArgs
{
    public IReadOnlyList<ThreadId> Threads { get; } = threads;
}

/// <summary>
/// 未回覆提醒：只存在這台電腦的本機狀態加上本機排程，不送出任何伺服器命令。
/// 提醒在期限到了而討論串沒有別人在自己那封郵件之後的郵件時觸發；收到這種郵件時自動取消（已回覆）。
/// 錯過的期限（睡眠或關機跨過期限）在啟動與恢復時立即觸發，觸發前仍先檢查有沒有回覆。
/// 「取消提醒」與「已看過」是兩個不同的動作：前者刪除提醒，後者只清除已觸發的提醒的需要處理與排序。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IReminderService
{
    /// <summary>
    /// 提醒改變之後引發（設定、取消、已看過、觸發、自動取消、開啟後清除排序、撰寫時的提醒生效），在提交寫入之後的執行緒上；
    /// 介面要自行轉到介面執行緒。
    /// </summary>
    event EventHandler<ReminderChangedEventArgs>? Changed;

    /// <summary>
    /// 對最後一封可見郵件是自己寄出的討論串設定提醒：記錄那封郵件的 Message-ID 與期限，並建立一個期限排程。
    /// 同一個討論串原本的提醒（等待中或已觸發）被取代。
    /// </summary>
    /// <param name="thread">討論串。</param>
    /// <param name="dueAt">期限；必須晚於現在。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dueAt"/> 不晚於現在；沒有寫入。</exception>
    Task<ReminderSetStatus> SetAsync(ThreadId thread, DateTimeOffset dueAt, CancellationToken cancellationToken);

    /// <summary>取消提醒：刪除討論串等待中或已觸發的提醒與它的期限排程。沒有有效提醒的討論串略過。</summary>
    /// <returns>取消了提醒的討論串，依呼叫端給的順序。</returns>
    Task<IReadOnlyList<ThreadId>> CancelAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken);

    /// <summary>
    /// 已看過：已觸發而未看過的提醒不再計入需要處理，也不再以觸發時間排序；提醒本身保留到取消或收到回覆。
    /// 沒有這種提醒的討論串略過。
    /// </summary>
    /// <returns>改變了的討論串，依呼叫端給的順序。</returns>
    Task<IReadOnlyList<ThreadId>> MarkSeenAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken);

    /// <summary>討論串等待中或已觸發的提醒；沒有時為 <see langword="null"/>。</summary>
    Task<ThreadReminder?> GetAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>所有等待中或已觸發的提醒（只含可見的討論串），依期限由早到晚。</summary>
    Task<IReadOnlyList<ThreadReminder>> ListActiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 使用者開啟了已觸發的討論串：清除收件匣中依觸發時間的排序，討論串回到它依最後一封郵件的時間所在的位置。
    /// 需要處理不受影響（要按「已看過」）。沒有這種排序時不做任何事。
    /// </summary>
    Task ClearOrderAsync(ThreadId thread, CancellationToken cancellationToken);
}
