using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Drafts;

/// <summary>草稿的狀態。</summary>
public enum DraftState
{
    /// <summary>編輯中：以它的本機草稿郵件出現在清單、計數與閱讀區。</summary>
    Editing,

    /// <summary>已捨棄：暫時的墓碑，10 秒內可以復原；之後連同伺服器上的副本刪除。</summary>
    Discarded,

    /// <summary>已提交：已凍結成一筆寄送，不在清單中；寄送返回草稿時回到編輯中。</summary>
    Submitted,
}

/// <summary>草稿在伺服器草稿資料夾的保存狀態，撰寫檢視的「伺服器」部分依它顯示。</summary>
public enum DraftServerState
{
    /// <summary>等待同步：目前的修訂還沒有上傳（含還沒有修改、不會上傳的草稿）。</summary>
    Pending,

    /// <summary>已同步：伺服器上的副本就是目前的修訂。</summary>
    Synced,

    /// <summary>只保存在這台電腦：帳號沒有草稿資料夾或伺服器不支援安全的草稿同步；這不是錯誤。</summary>
    LocalOnly,

    /// <summary>無法同步：最後一次同步失敗，稍後重試；本機的編輯與寄送不受影響。</summary>
    Failed,
}

/// <summary>伺服器的保存狀態與失敗的原因。</summary>
/// <param name="State">狀態。</param>
/// <param name="ErrorCategory">失敗時的錯誤類別名稱；其他狀態為 <see langword="null"/>。</param>
/// <param name="ErrorReason">失敗時的原因名稱；其他狀態為 <see langword="null"/>。</param>
public sealed record DraftServerStatus(DraftServerState State, string? ErrorCategory = null, string? ErrorReason = null);

/// <summary>草稿附件的來源。</summary>
public enum DraftAttachmentSource
{
    /// <summary>從檔案加入（對話框、拖放、貼上檔案）。</summary>
    File,

    /// <summary>從來源郵件複製（轉寄的附件、引文的內嵌資源、以附件轉寄的原始郵件、採用的伺服器草稿）。</summary>
    Message,

    /// <summary>貼上或拖入的圖片。</summary>
    Paste,

    /// <summary>簽名或範本的內嵌圖片。</summary>
    Asset,
}

/// <summary>附件失敗的原因。</summary>
public enum DraftAttachmentFailure
{
    /// <summary>無法讀取檔案或寫入內容檔案區。</summary>
    ReadFailed,

    /// <summary>加入之後附件與內嵌圖片的總和超過上限。</summary>
    TooLarge,

    /// <summary>來源郵件已不存在或無法下載（例如離線）。</summary>
    SourceUnavailable,
}

/// <summary>草稿的一個附件或內嵌圖片。</summary>
/// <param name="Id">附件的識別碼（在所有草稿之間唯一）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Size">位元組數；加入中是預估值，失敗時可能是 0。</param>
/// <param name="State">狀態。</param>
public sealed record DraftAttachment(long Id, string FileName, string ContentType, long Size, DraftAttachmentState State)
{
    /// <summary>內嵌圖片的 Content-ID（不含角括號，文件以 <c>cid:</c> 參照它）；一般附件為 <see langword="null"/>。</summary>
    public string? ContentId { get; init; }

    /// <summary>是內嵌圖片；附件清單只顯示不是內嵌圖片的附件。</summary>
    public bool IsInline => ContentId is not null;

    /// <summary>來源。</summary>
    public DraftAttachmentSource Source { get; init; }

    /// <summary>失敗的原因；不是失敗狀態時為 <see langword="null"/>。</summary>
    public DraftAttachmentFailure? Failure { get; init; }

    /// <summary>失敗的附件可以重新嘗試（還知道到哪裡取得內容：檔案的路徑或來源郵件）。</summary>
    public bool CanRetry { get; init; }
}

/// <summary>撰寫檢視開啟一份草稿需要的全部狀態：最後一次提交的修訂。</summary>
/// <param name="Id">草稿。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="State">狀態。</param>
/// <param name="Identity">寄件身分；新信在多帳號而且還沒有選擇時為 <see langword="null"/>。</param>
/// <param name="Addresses">收件者、副本與密件副本。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Format">內文格式。</param>
/// <param name="Revision">修訂；保存時以它作為預期的修訂。</param>
/// <param name="IsPristine">建立之後沒有任何使用者修改；撰寫檢視關閉時刪除。</param>
/// <param name="SavedAt">最後保存的時間。</param>
/// <param name="Server">伺服器的保存狀態。</param>
public sealed record DraftEditState(
    DraftId Id,
    AccountId Account,
    DraftKind Kind,
    DraftState State,
    IdentityId? Identity,
    DraftAddresses Addresses,
    string Subject,
    DraftFormat Format,
    long Revision,
    bool IsPristine,
    DateTimeOffset SavedAt,
    DraftServerStatus Server)
{
    /// <summary>
    /// 編輯器的文件模型（JSON）。建立時是推導出的初始文件；從伺服器採用、還沒在編輯器開啟過的草稿可能只有 <see cref="ImportHtml"/>。
    /// </summary>
    public string? Document { get; init; }

    /// <summary>
    /// 待轉換的匯入 HTML（再次寄送與採用的伺服器草稿，已消毒）：撰寫檢視開啟時以編輯器的 <c>importHtml</c> 轉為文件，
    /// 之後第一次保存時清除。沒有時為 <see langword="null"/>。
    /// </summary>
    public string? ImportHtml { get; init; }

    /// <summary>最後一次保存時編輯器序列化的 HTML；建立之後還沒有保存過時為 <see langword="null"/>。</summary>
    public string? BodyHtml { get; init; }

    /// <summary>最後一次保存時編輯器序列化的純文字；建立之後還沒有保存過時為 <see langword="null"/>。</summary>
    public string? BodyText { get; init; }

    /// <summary>附件與內嵌圖片，依加入的順序。</summary>
    public IReadOnlyList<DraftAttachment> Attachments { get; init; } = [];

    /// <summary>草稿的 Message-ID（含角括號）；修訂之間不變，寄出時沿用。</summary>
    public string MessageIdHeader { get; init; } = string.Empty;

    /// <summary>回覆、轉寄與再次寄送的來源郵件；新信或來源已被清除時為 <see langword="null"/>。</summary>
    public MessageId? Source { get; init; }

    /// <summary>編輯中的草稿的本機草稿郵件；其他狀態為 <see langword="null"/>。</summary>
    public MessageId? LocalMessage { get; init; }

    /// <summary>本機草稿郵件所屬的討論串；其他狀態可能為 <see langword="null"/>。</summary>
    public ThreadId? Thread { get; init; }

    /// <summary>這份草稿是哪一份草稿的衝突副本；不是衝突副本時為 <see langword="null"/>。</summary>
    public DraftId? ConflictOf { get; init; }

    /// <summary>撰寫檢視預設顯示主旨欄（回覆與全部回覆預設收起）。</summary>
    public bool ShowSubject => Kind is not (DraftKind.Reply or DraftKind.ReplyAll);

    /// <summary>撰寫檢視開啟時的焦點：收件者是空的時在收件者，否則主旨是空的時在主旨，否則在內文的開頭。</summary>
    public ComposeFocus InitialFocus =>
        Addresses.To.Count == 0 ? ComposeFocus.Recipients
        : string.IsNullOrWhiteSpace(Subject) ? ComposeFocus.Subject
        : ComposeFocus.Body;
}
