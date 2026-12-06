using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>活動明細中一個批次在一個帳號的狀態。</summary>
public enum ActivityBatchState
{
    /// <summary>還有操作等待送出、送出中或等待目的地，而且沒有失敗的操作。</summary>
    Pending,

    /// <summary>至少一個操作失敗，需要使用者重試或放棄。</summary>
    Failed,
}

/// <summary>操作最後一次的錯誤。</summary>
/// <param name="Category">錯誤類別：<see cref="Accounts.MailErrorCategory"/> 的名稱。</param>
/// <param name="Reason">
/// 原因：<see cref="Accounts.MailErrorReason"/> 的名稱，或操作特有的原因（資料夾被重建、結果不明而且資料夾被重建、
/// 資料夾唯讀、空間不足、伺服器不支援）的名稱。介面以它對應說明文字，不認得的原因使用一般的說明。
/// </param>
/// <param name="Code">伺服器的回應碼（例如 <c>NONEXISTENT</c>）；沒有時為 <see langword="null"/>。</param>
public sealed record ActivityError(string Category, string Reason, string? Code);

/// <summary>活動明細的一列：一個批次在一個帳號中還沒結束或失敗的操作。跨帳號的批次在每個帳號各一列。</summary>
/// <param name="Batch">批次。重試與放棄以它指稱，作用在整個批次（所有帳號）。</param>
/// <param name="Account">帳號。</param>
/// <param name="Action">
/// 批次的動作名稱：<see cref="MailActionKind"/> 的名稱，清空資料夾是 <c>EmptyFolder</c>。介面以它對應說明文字，
/// 不認得的名稱使用一般的說明。
/// </param>
/// <param name="ThreadCount">批次處理的討論串數（整個批次）。</param>
/// <param name="CreatedAt">批次建立的時間。</param>
/// <param name="State">這個帳號中的狀態。</param>
/// <param name="LastError">
/// 這個帳號中最近一次的錯誤：失敗的批次是失敗的原因；等待中的批次是最後一次沒有送出的原因（例如連線中斷），
/// 沒有時為 <see langword="null"/>。
/// </param>
/// <param name="CanRetry">失敗而且可以重試：資料夾、目的地與標籤都還在，而且不是伺服器不支援。</param>
/// <param name="Threads">受影響的討論串（這個帳號中這些操作的目標郵件所屬的），供「顯示郵件」選取。</param>
public sealed record ActivityBatch(
    long Batch,
    AccountId Account,
    string Action,
    int ThreadCount,
    DateTimeOffset CreatedAt,
    ActivityBatchState State,
    ActivityError? LastError,
    bool CanRetry,
    IReadOnlyList<ThreadId> Threads)
{
    /// <summary>批次由來信規則寫入時，規則在寫入當時的名稱；其他批次為 <see langword="null"/>。</summary>
    public string? RuleName { get; init; }
}

/// <summary>
/// 活動明細、需要處理與狀態列的「N 個變更等待送出」使用的操作日誌讀取與動作。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IOperationActivity
{
    /// <summary>
    /// 所有帳號還沒結束或失敗的批次，依帳號、再依建立的順序。完成與取消的批次不在其中。
    /// </summary>
    ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 有失敗的操作以這個討論串的郵件為目標的批次；閱讀區的行內通知用它。沒有時是空的。
    /// </summary>
    ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>帳號中還沒結束（等待中、送出中、等待目的地）的操作數；狀態列用它。</summary>
    ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// 重試批次中失敗的操作：回到等待中、重試次數歸零；世代不同的先在資料夾的新世代以郵件找到目標（找不到的略過）。
    /// 不能重試的操作（<see cref="ActivityBatch.CanRetry"/> 為假）維持失敗。批次已沒有失敗的操作時不做任何事。
    /// </summary>
    ValueTask RetryAsync(long batch, CancellationToken cancellationToken);

    /// <summary>放棄批次：取消它失敗的操作與相依於它們的操作，介面回到已確認狀態。不能復原。</summary>
    ValueTask AbandonAsync(long batch, CancellationToken cancellationToken);

    /// <summary>
    /// 操作日誌可能改變時引發（操作的建立、狀態轉換、重試與放棄），訂閱者再讀取；可能在任何執行緒上、
    /// 短時間內多次引發，介面自行轉到介面執行緒並合併。
    /// </summary>
    event EventHandler? Changed;
}
