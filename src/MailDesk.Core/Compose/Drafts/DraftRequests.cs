using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Drafts;

/// <summary>建立一份草稿的要求。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Format">內文格式（撰寫格式的設定）。</param>
public sealed record DraftCreateRequest(DraftKind Kind, DraftFormat Format)
{
    /// <summary>
    /// 來源郵件：回覆、全部回覆、轉寄、以附件轉寄與再次寄送必須提供（逐封的命令是那一封，討論串的命令是推導的回覆目標）；
    /// 新信不使用。
    /// </summary>
    public MessageId? Source { get; init; }

    /// <summary>新信：目前的檢視只屬於一個帳號時是那個帳號，否則為 <see langword="null"/>。</summary>
    public AccountId? ViewAccount { get; init; }

    /// <summary>新信：設定的預設寄件身分；沒有設定時為 <see langword="null"/>。</summary>
    public IdentityId? DefaultIdentity { get; init; }

    /// <summary>新信：<c>mailto:</c> 網址解析的結果；沒有時為 <see langword="null"/>。</summary>
    public MailtoMessage? Mailto { get; init; }
}

/// <summary>建立草稿的結果。</summary>
public enum DraftCreateStatus
{
    /// <summary>建立了新的草稿。</summary>
    Created,

    /// <summary>
    /// 同一封目標郵件已經有編輯中的回覆或全部回覆草稿：傳回最後保存的那一份，種類不同時已轉換
    /// （轉換寫入新的修訂並通知監看者）。
    /// </summary>
    Reused,

    /// <summary>來源郵件不存在（已被清除或已沒有任何副本），或它本身是本機草稿。</summary>
    SourceNotFound,

    /// <summary>沒有任何帳號可以擁有這份草稿。</summary>
    NoAccount,
}

/// <summary>建立草稿的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Draft">建立或沿用的草稿；失敗時為 <see langword="null"/>。</param>
public sealed record DraftCreateResult(DraftCreateStatus Status, DraftId? Draft);

/// <summary>
/// 一次保存：撰寫檢視的全部欄位與編輯器產生的文件、HTML 與純文字。保存是整份寫入，不是欄位的差異。
/// </summary>
/// <param name="Draft">草稿。</param>
/// <param name="ExpectedRevision">撰寫檢視所知的修訂（上一次讀取或保存的結果）；與目前的修訂不同時不寫入。</param>
/// <param name="Identity">寄件身分；新信在多帳號時可以還沒有選擇。</param>
/// <param name="Addresses">收件者、副本與密件副本。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Format">內文格式。</param>
/// <param name="Document">編輯器的文件模型（JSON）。</param>
/// <param name="Html">編輯器序列化的 HTML。</param>
/// <param name="Text">編輯器序列化的純文字。</param>
/// <param name="UserModified">
/// 這次保存包含使用者的修改（編輯器回報的使用者編輯、收件者、主旨或身分的改變）；簽名的自動替換、游標與選取的移動不算。
/// 一旦為是，草稿就不再是未修改。
/// </param>
public sealed record DraftSaveRequest(
    DraftId Draft,
    long ExpectedRevision,
    IdentityId? Identity,
    DraftAddresses Addresses,
    string Subject,
    DraftFormat Format,
    string Document,
    string Html,
    string Text,
    bool UserModified);

/// <summary>保存的結果。</summary>
public enum DraftSaveStatus
{
    /// <summary>已寫入新的修訂。</summary>
    Saved,

    /// <summary>
    /// 預期的修訂與目前的修訂不同（另一個撰寫檢視或種類轉換已寫入新的修訂），沒有寫入；
    /// 撰寫檢視應重新讀取草稿。
    /// </summary>
    Conflict,

    /// <summary>草稿不存在或不是編輯中（已捨棄、已提交或已刪除），沒有寫入。</summary>
    NotEditable,

    /// <summary>
    /// 身分不存在，或屬於其他帳號而草稿不是新信（回覆、轉寄與再次寄送只能使用來源帳號的身分），沒有寫入。
    /// </summary>
    InvalidIdentity,
}

/// <summary>保存的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Revision">寫入之後（或衝突時目前）的修訂；草稿不存在時是 0。</param>
/// <param name="SavedAt">寫入的時間；沒有寫入時為 <see langword="null"/>。</param>
public sealed record DraftSaveResult(DraftSaveStatus Status, long Revision, DateTimeOffset? SavedAt);

/// <summary>從檔案加入附件的結果。</summary>
public enum AttachmentAddStatus
{
    /// <summary>已加入，狀態是加入中；完成後改為就緒或失敗並通知監看者。</summary>
    Added,

    /// <summary>路徑是資料夾，不能加入。</summary>
    Folder,

    /// <summary>加入這個檔案之後，附件與內嵌圖片的總和會超過上限，拒絕這個檔案。</summary>
    TooLarge,

    /// <summary>檔案不存在或無法取得大小。</summary>
    Unreadable,

    /// <summary>草稿不存在或不是編輯中。</summary>
    NotEditable,
}

/// <summary>一個檔案的加入結果。</summary>
/// <param name="Path">要求的路徑。</param>
/// <param name="Status">結果。</param>
/// <param name="Attachment">加入的附件；沒有加入時為 <see langword="null"/>。</param>
public sealed record AttachmentAddResult(string Path, AttachmentAddStatus Status, long? Attachment);

/// <summary>加入貼上或拖入的圖片的結果。</summary>
/// <param name="Status">結果（不會是 <see cref="AttachmentAddStatus.Folder"/>）。</param>
/// <param name="Attachment">加入的附件；沒有加入時為 <see langword="null"/>。</param>
/// <param name="ContentId">
/// HTML 草稿中成為內嵌圖片時的 Content-ID（不含角括號），呼叫端以它在編輯器插入圖片；
/// 純文字草稿中成為一般附件，為 <see langword="null"/>。
/// </param>
public sealed record PastedImageResult(AttachmentAddStatus Status, long? Attachment, string? ContentId);

/// <summary>關閉撰寫檢視的結果。</summary>
public enum DraftCloseResult
{
    /// <summary>已清除開啟中的旗標。</summary>
    Closed,

    /// <summary>草稿是未修改的編輯中草稿，已刪除。</summary>
    Deleted,

    /// <summary>草稿不存在。</summary>
    NotFound,
}

/// <summary>採用伺服器上的草稿郵件的結果。</summary>
public enum DraftAdoptStatus
{
    /// <summary>建立了一份編輯中的草稿，內容取自那封郵件；那封郵件成為被取代的伺服器副本。</summary>
    Created,

    /// <summary>那封郵件已經屬於一份本機草稿（本機草稿郵件或被取代的副本），傳回那份草稿。</summary>
    AlreadyLocal,

    /// <summary>郵件不存在、不是草稿，或沒有 Message-ID。</summary>
    NotAdoptable,

    /// <summary>內文或附件尚未下載而且現在無法下載（例如離線），沒有建立草稿。</summary>
    ContentUnavailable,
}

/// <summary>採用的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Draft">建立或既有的草稿；沒有時為 <see langword="null"/>。</param>
public sealed record DraftAdoptResult(DraftAdoptStatus Status, DraftId? Draft);

/// <summary>上一次執行沒有正常關閉、仍有內容的一份草稿（啟動時的通知列出它們）。</summary>
/// <param name="Draft">草稿。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="Subject">主旨。</param>
/// <param name="SavedAt">最後保存的時間。</param>
public sealed record RecoveredDraft(DraftId Draft, AccountId Account, DraftKind Kind, string Subject, DateTimeOffset SavedAt);

/// <summary>已就緒附件的內容。</summary>
/// <param name="Content">內容；呼叫端負責釋放。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="FileName">檔名。</param>
/// <param name="Length">位元組數。</param>
public sealed record DraftAttachmentContent(Stream Content, string ContentType, string FileName, long Length);

/// <summary>草稿的哪一部分改變了；監看者收到後重新讀取需要的部分。</summary>
[Flags]
public enum DraftChangeKinds
{
    None = 0,

    /// <summary>寫入了新的修訂（保存、種類轉換、採用）。</summary>
    Saved = 1,

    /// <summary>附件加入、完成、失敗、移除或重新嘗試。</summary>
    Attachments = 2,

    /// <summary>伺服器的保存狀態改變。</summary>
    Server = 4,

    /// <summary>狀態改變（捨棄、復原、提交、返回草稿）或草稿被刪除。</summary>
    State = 8,
}
