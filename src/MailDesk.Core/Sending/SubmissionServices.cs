using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Sending;

/// <summary>寄送的排程：送出前倒數或延後寄送的時間。</summary>
/// <param name="DueAt">
/// 預定寄出的時間：排程中是等待中排程的到期時間；排程已錯過的需要處理是錯過的那個時間。
/// </param>
/// <param name="IsDelayed">延後寄送（可以變更時間）；送出前倒數為假。</param>
public sealed record SubmissionSchedule(DateTimeOffset DueAt, bool IsDelayed);

/// <summary>使用者要求核對結果待確認的寄送之後的進度。</summary>
public enum ReconciliationState
{
    /// <summary>已要求，等帳號連線時在寄件備份中尋找。</summary>
    Requested,

    /// <summary>寄件備份（使用標籤的帳號為所有郵件）中找不到這封郵件；伺服器仍可能已經寄出，寄送維持結果待確認。</summary>
    NotFound,
}

/// <summary>結果待確認的寄送最近一次核對的進度。找到時寄送直接改為已接受，所以這裡沒有「找到」。</summary>
/// <param name="State">進度。</param>
/// <param name="CheckedAt">找不到時是核對完成的時間；已要求而還沒完成時為 <see langword="null"/>。</param>
public sealed record SubmissionReconciliation(ReconciliationState State, DateTimeOffset? CheckedAt);

/// <summary>寄件副本的狀態與最後一次的錯誤。</summary>
/// <param name="Policy">帳號的寄件副本政策。</param>
/// <param name="State">狀態。</param>
/// <param name="LastError">最後一次明確失敗的類別與原因（沒有代碼）；沒有時為 <see langword="null"/>。</param>
public sealed record SentCopyStatus(SentCopyPolicy Policy, SentCopyState State, SubmissionError? LastError);

/// <summary>待寄匣的一列：一筆寄送的提交與寄件副本兩行狀態，以及現在可以採取的動作。</summary>
/// <param name="Id">寄送。</param>
/// <param name="Account">帳號。</param>
/// <param name="Draft">返回草稿時回到編輯中的草稿；已接受之後為 <see langword="null"/>。</param>
/// <param name="Subject">主旨；沒有主旨時是空字串。</param>
/// <param name="Recipients">收件者、副本、密件副本依序合併的清單，供收件者摘要顯示。</param>
/// <param name="State">提交的狀態。</param>
/// <param name="AttentionReason">需要處理的原因；狀態不是需要處理時為 <see langword="null"/>。</param>
/// <param name="Schedule">排程中與排程已錯過時的排程；其他時候為 <see langword="null"/>。</param>
/// <param name="Attempts">已經失敗而計入次數的暫時性嘗試。</param>
/// <param name="NextAttemptAt">待送出而且在等重試的時間時，下一次嘗試的時間；其他時候為 <see langword="null"/>。</param>
/// <param name="LastError">最後一次提交失敗的細節；已接受之後為 <see langword="null"/>。</param>
/// <param name="RejectedRecipients">最後一次提交被拒的收件者與原因；沒有時是空的。</param>
/// <param name="ServerResponse">伺服器最後的回應：已接受時是接受的回應，永久失敗時是拒絕的回應；沒有時為 <see langword="null"/>。</param>
/// <param name="SendAction">凍結時選擇的送出動作。</param>
/// <param name="Copy">寄件副本的狀態。</param>
/// <param name="CreatedAt">凍結的時間。</param>
/// <param name="AcceptedAt">提交被接受的時間；還沒有時為 <see langword="null"/>。</param>
/// <param name="Actions">現在合法的動作，依介面列出的順序。</param>
public sealed record OutboxEntry(
    SubmissionId Id,
    AccountId Account,
    DraftId? Draft,
    string Subject,
    IReadOnlyList<EmailAddress> Recipients,
    SubmissionState State,
    SubmissionAttentionReason? AttentionReason,
    SubmissionSchedule? Schedule,
    int Attempts,
    DateTimeOffset? NextAttemptAt,
    SubmissionError? LastError,
    IReadOnlyList<RejectedRecipient> RejectedRecipients,
    string? ServerResponse,
    SendAction SendAction,
    SentCopyStatus Copy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcceptedAt,
    IReadOnlyList<SubmissionAction> Actions)
{
    /// <summary>
    /// 結果待確認時使用者要求的核對的進度；沒有要求過，或寄送不是結果待確認時為 <see langword="null"/>。
    /// 找不到時待寄匣說明「寄件備份中找不到這封郵件；伺服器仍可能已經寄出」。
    /// </summary>
    public SubmissionReconciliation? Reconciliation { get; init; }
}

/// <summary>
/// 待寄匣與寄送介面使用的寄送讀取。所有方法都可以從任何執行緒呼叫，讀取走唯讀連線。
/// </summary>
public interface ISubmissionReader
{
    /// <summary>
    /// 待寄匣中的寄送，依建立的順序：還沒被接受的，以及接受不到 24 小時、或寄件副本還沒完成的已接受寄送。
    /// 寄件副本已完成（或不需要）而且接受超過 24 小時的寄送不在其中。
    /// </summary>
    ValueTask<IReadOnlyList<OutboxEntry>> ListAsync(CancellationToken cancellationToken);

    /// <summary>一筆寄送；已不存在（返回草稿、捨棄、帳號被移除或保留期限已過）時為 <see langword="null"/>。</summary>
    ValueTask<OutboxEntry?> GetAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>帳號的寄件是否暫停；帳號不存在時為假。</summary>
    ValueTask<bool> IsSendingPausedAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// 寄送可能改變時引發：任何寫入寄送的交易提交之後（包括排程到期、寄送工作者的轉換與帳號的移除）。
    /// 訂閱者再讀取；可能在任何執行緒上、短時間內多次引發，介面自行轉到介面執行緒並合併。
    /// </summary>
    event EventHandler? Changed;
}

/// <summary>命令的結果。</summary>
public enum SubmissionCommandStatus
{
    /// <summary>轉換完成。</summary>
    Completed,

    /// <summary>目前的狀態不允許這個命令；結果帶有目前的狀態，介面依它說明（例如「已經開始寄送，無法取消」）。</summary>
    NotAllowed,

    /// <summary>寄送已不存在（已返回草稿、捨棄或帳號被移除）。</summary>
    NotFound,
}

/// <summary>一個寄送命令的結果。介面只依它顯示，不自行推測。</summary>
/// <param name="Status">結果。</param>
/// <param name="State">
/// 完成時是新的狀態（寄送被刪除時為 <see langword="null"/>）；不允許時是目前的狀態；不存在時為 <see langword="null"/>。
/// </param>
/// <param name="Draft">返回草稿與捨棄完成時，回到編輯中的草稿；其他時候為 <see langword="null"/>。</param>
public readonly record struct SubmissionCommandResult(SubmissionCommandStatus Status, SubmissionState? State, DraftId? Draft = null)
{
    /// <summary>轉換完成。</summary>
    public bool Succeeded => Status == SubmissionCommandStatus.Completed;
}

/// <summary>
/// 待寄匣與寄送介面的命令。每個命令是一個以「目前狀態」為條件的寫入交易：先完成的轉換勝出，
/// 例如倒數到期與按下取消同時發生時只有一個成功，介面依傳回的結果顯示。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface ISubmissionCommands
{
    /// <summary>立即寄送：排程中（取消它的排程）或排程已錯過與還原的需要處理改為待送出。</summary>
    ValueTask<SubmissionCommandResult> SendNowAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 返回草稿：排程中、待送出、結果待確認或需要處理的寄送被刪除（連同它的排程），草稿回到編輯中並重新出現在清單；
    /// 結果帶有草稿，撰寫檢視開啟它。結果待確認時郵件可能已經寄出，介面要先說明重複寄送的風險。
    /// </summary>
    ValueTask<SubmissionCommandResult> ReturnToDraftAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 變更排程中的延後寄送的時間：取消原本的排程並建立新的排程。送出前倒數不能變更時間。
    /// 還原的需要處理也以它重新選擇寄送時間，改為排程中的延後寄送。
    /// </summary>
    /// <param name="submission">寄送。</param>
    /// <param name="sendAt">新的時間，必須晚於現在。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sendAt"/> 不晚於現在。</exception>
    ValueTask<SubmissionCommandResult> RescheduleAsync(SubmissionId submission, DateTimeOffset sendAt, CancellationToken cancellationToken);

    /// <summary>
    /// 重試需要處理的寄送：回到待送出、嘗試次數歸零。原因是帳號已停用或寄件設定已改變時，凍結的設定版本更新為目前的版本
    /// （介面先讓使用者確認目前的設定）。寄件者已被刪除與排程已錯過不能重試。
    /// </summary>
    ValueTask<SubmissionCommandResult> RetryAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 捨棄需要處理的寄送：寄送被刪除，草稿回到編輯中；呼叫端接著以草稿的捨棄刪除結果中的草稿。
    /// 寄件者已被刪除與排程已錯過不提供捨棄。
    /// </summary>
    ValueTask<SubmissionCommandResult> DiscardAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>使用者確認結果待確認的郵件已經寄出：改為已接受，開始寄件副本與送出後的處理。</summary>
    ValueTask<SubmissionCommandResult> ConfirmSentAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 重新寄送結果待確認的郵件：以同一份快照與同一個 Message-ID 回到待送出。收件者可能收到兩封，介面先確認。
    /// </summary>
    ValueTask<SubmissionCommandResult> ResendAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 開啟或關閉帳號的寄件暫停。暫停時待送出的寄送不開始提交，排程到期照常改為待送出。
    /// </summary>
    /// <returns>帳號存在而且已寫入時為真。</returns>
    ValueTask<bool> SetSendingPausedAsync(AccountId account, bool paused, CancellationToken cancellationToken);
}

/// <summary>
/// 待寄匣中與寄件備份有關的兩個命令：核對結果待確認的寄送、重試失敗的寄件副本。兩者都只記下要求，
/// 實際的尋找與附加由帳號的同步執行者在連線時執行，結果以 <see cref="ISubmissionReader.Changed"/> 通知。
/// 任何一個都不會再次提交郵件。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface ISentCopyCommands
{
    /// <summary>
    /// 要求核對結果待確認的寄送：在寄件備份（使用標籤的帳號為所有郵件）中以 Message-ID 尋找完全相同的郵件。
    /// 找到時寄送改為已接受、找到的那一份就是寄件副本；找不到時維持結果待確認，<see cref="OutboxEntry.Reconciliation"/>
    /// 成為 <see cref="ReconciliationState.NotFound"/>。核對不會重新寄送。
    /// </summary>
    /// <returns>
    /// 已記下要求時是完成並帶目前的狀態（結果待確認）；不是結果待確認時是不允許並帶目前的狀態；寄送不存在時是不存在。
    /// </returns>
    ValueTask<SubmissionCommandResult> ReconcileAsync(SubmissionId submission, CancellationToken cancellationToken);

    /// <summary>
    /// 重試失敗的寄件副本：寄件副本回到等待、明確失敗的次數歸零，帳號連線時立即重新核對與附加。提交的狀態不變。
    /// </summary>
    /// <returns>
    /// 完成時帶目前的提交狀態（已接受）；寄件副本不是失敗時是不允許並帶目前的提交狀態；寄送不存在時是不存在。
    /// </returns>
    ValueTask<SubmissionCommandResult> RetryCopyAsync(SubmissionId submission, CancellationToken cancellationToken);
}
