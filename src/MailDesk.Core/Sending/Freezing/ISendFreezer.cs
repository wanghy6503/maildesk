using MailDesk.Core.Compose;
using MailDesk.Core.Reminders;

namespace MailDesk.Core.Sending.Freezing;

/// <summary>送出前檢查讀到的草稿事實與檢查的結果。</summary>
/// <param name="Draft">草稿。</param>
/// <param name="Revision">檢查所依據的修訂；凍結時以它為條件，所以檢查過的內容就是寄出的內容。</param>
/// <param name="Check">阻擋與警告。</param>
/// <param name="HasPendingAttachments">還有加入中的附件：凍結之前要先等待（<see cref="ISendFreezer.WaitForAttachmentsAsync"/>）。</param>
/// <param name="Addresses">收件者、副本與密件副本（收件者摘要、有問題的位址在哪一個欄位）。</param>
public sealed record SendPreparation(
    DraftId Draft,
    long Revision,
    SendCheckResult Check,
    bool HasPendingAttachments,
    DraftAddresses Addresses);

/// <summary>凍結的要求。</summary>
/// <param name="Draft">要凍結的草稿。</param>
/// <param name="ExpectedRevision">預期的修訂（<see cref="SendPreparation.Revision"/>）；草稿已有更新的修訂時不凍結。</param>
public sealed record SendFreezeRequest(DraftId Draft, long ExpectedRevision)
{
    /// <summary>送出動作；寄送並封存只對回覆與轉寄類的草稿有效，其他草稿以寄送凍結。</summary>
    public SendAction Action { get; init; } = SendAction.Send;

    /// <summary>送出前倒數；零表示凍結之後直接待送出。與 <see cref="SendAt"/> 不能同時給。</summary>
    public TimeSpan Countdown { get; init; }

    /// <summary>延後寄送的時間，必須晚於凍結的時刻；不是延後寄送時為 <see langword="null"/>。</summary>
    public DateTimeOffset? SendAt { get; init; }

    /// <summary>
    /// 「若沒有回覆就提醒我」：與寄送在同一個交易中記錄，寄送被伺服器接受之後才生效；返回草稿或捨棄時不建立提醒。
    /// 不設定提醒時為 <see langword="null"/>。
    /// </summary>
    public ReminderRequest? Reminder { get; init; }
}

/// <summary>凍結的結果。</summary>
public enum SendFreezeStatus
{
    /// <summary>已凍結：草稿改為已提交，寄送已建立（排程中或待送出）。</summary>
    Frozen,

    /// <summary>草稿已不存在或不是編輯中（已寄出、已捨棄或被刪除）。</summary>
    DraftNotEditable,

    /// <summary>草稿在檢查之後被修改（有更新的修訂或附件改變）；沒有寫入任何東西，重新檢查後可以再寄送。</summary>
    DraftChanged,

    /// <summary>沒有寄件身分、身分已不存在、不屬於草稿的帳號，或帳號已停用。</summary>
    IdentityUnavailable,

    /// <summary>收件者、副本、密件副本都是空的。</summary>
    NoRecipients,

    /// <summary>還有加入中或失敗的附件。</summary>
    AttachmentsNotReady,

    /// <summary>附件的內容已不在這台電腦上（需要重新加入）。</summary>
    AttachmentContentMissing,

    /// <summary>延後寄送的時間在凍結的時刻已經過去。</summary>
    SendTimeInPast,
}

/// <summary>凍結的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Submission">已凍結時是新建立的寄送；其他時候為 <see langword="null"/>。</param>
public sealed record SendFreezeResult(SendFreezeStatus Status, SubmissionId? Submission = null)
{
    /// <summary>已凍結。</summary>
    public bool Succeeded => Status == SendFreezeStatus.Frozen;
}

/// <summary>
/// 按下寄送之後、寄送進入狀態機之前的服務：送出前檢查的事實、寄送前等待附件，以及凍結（組裝快照、建立寄送、草稿改為已提交）。
/// 呼叫端先保存草稿，再依序 <see cref="PrepareAsync"/>、（有加入中的附件時）<see cref="WaitForAttachmentsAsync"/> 後重新準備，
/// 最後以準備時的修訂 <see cref="FreezeAsync"/>。所有方法都可以從任何執行緒呼叫，不連網。
/// </summary>
public interface ISendFreezer
{
    /// <summary>寄送前等待附件加入的上限。</summary>
    static TimeSpan AttachmentWait => TimeSpan.FromSeconds(20);

    /// <summary>
    /// 讀取草稿最新的修訂，以它的身分與帳號狀態、收件者、主旨與附件，加上編輯器提供的使用者文字與空白範本變數數，做送出前檢查。
    /// </summary>
    /// <param name="draft">草稿。</param>
    /// <param name="userText">使用者撰寫的純文字（不含簽名、引文與轉寄標頭），由編輯器提供；無法取得時傳空字串。</param>
    /// <param name="unfilledVariables">文件中空白的範本變數數；無法取得時傳 0。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>檢查的結果；草稿不存在或不是編輯中時為 <see langword="null"/>。</returns>
    Task<SendPreparation?> PrepareAsync(DraftId draft, string userText, int unfilledVariables, CancellationToken cancellationToken = default);

    /// <summary>等到草稿沒有加入中的附件，最多 <see cref="AttachmentWait"/>。</summary>
    /// <returns>附件都已不是加入中（就緒或失敗）時為 <see langword="true"/>；逾時為 <see langword="false"/>。</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    Task<bool> WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 凍結：讀取草稿的修訂並組裝 MIME 快照（寫入內容檔案區），再在一個寫入交易中確認草稿仍是同一個修訂與同樣的附件，
    /// 必要時換新 Message-ID（草稿的 Message-ID 網域與身分的網域不同時），建立寄送並把草稿改為已提交。
    /// 沒有成功時不改變草稿，也不建立寄送（留下的快照內容由內容檔案區的清理回收）。
    /// </summary>
    /// <exception cref="ArgumentException">同時給了倒數與延後寄送的時間，或倒數是負的。</exception>
    Task<SendFreezeResult> FreezeAsync(SendFreezeRequest request, CancellationToken cancellationToken = default);
}
