using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>寫入一份新的編輯中草稿所需的全部資料（建立時推導的第一個修訂）。</summary>
/// <param name="Account">所屬帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="MessageIdHeader">草稿的 Message-ID，可以帶角括號；儲存為不含角括號的正規化形式。</param>
/// <param name="Format">內文格式。</param>
public sealed record NewDraft(AccountId Account, DraftKind Kind, string MessageIdHeader, DraftFormat Format)
{
    /// <summary>寄件身分；必須屬於 <see cref="Account"/>。</summary>
    public IdentityId? Identity { get; init; }

    public DraftAddresses Addresses { get; init; } = DraftAddresses.Empty;

    public string Subject { get; init; } = string.Empty;

    /// <summary>編輯器的初始文件（JSON）。</summary>
    public string? Document { get; init; }

    /// <summary>待轉換的匯入 HTML（已消毒）。</summary>
    public string? ImportHtml { get; init; }

    /// <summary>
    /// 第一個修訂就有的序列化結果（從伺服器匯入的內容），上傳與摘要使用它；推導出的草稿在第一次保存之前沒有，為 <see langword="null"/>。
    /// </summary>
    public string? BodyHtml { get; init; }

    /// <summary>第一個修訂就有的純文字序列化結果；同 <see cref="BodyHtml"/>。</summary>
    public string? BodyText { get; init; }

    /// <summary>
    /// 建立之後沒有任何使用者修改（撰寫檢視關閉時刪除、不上傳）。衝突副本保存的是別人的修改，所以不是未修改。
    /// </summary>
    public bool IsPristine { get; init; } = true;

    /// <summary>來源郵件與推導時使用的標頭；新信為 <see langword="null"/>。</summary>
    public SourceMessage? Source { get; init; }

    /// <summary>In-Reply-To（可以帶角括號）。</summary>
    public string? InReplyTo { get; init; }

    /// <summary>References 的識別（可以帶角括號），依標頭的順序。</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>本機草稿郵件所屬的討論串；<see langword="null"/> 或已不存在時建立新的討論串。</summary>
    public ThreadId? Thread { get; init; }

    /// <summary>建立時一起寫入的附件，依附件清單的順序。</summary>
    public IReadOnlyList<NewDraftAttachment> Attachments { get; init; } = [];

    /// <summary>採用伺服器上的草稿時，記為這份草稿的伺服器副本（視為已同步第一個修訂）。</summary>
    public DraftRemoteCopy? RemoteCopy { get; init; }

    /// <summary>這份草稿是哪一份草稿的衝突副本。</summary>
    public DraftId? ConflictOf { get; init; }
}

/// <summary>草稿記錄的伺服器副本。</summary>
/// <param name="Folder">副本所在的信箱（使用標籤的帳號是所有郵件）。</param>
/// <param name="UidValidity">信箱的世代。</param>
/// <param name="Uid">UID。</param>
/// <param name="GmailMessageId">使用標籤的帳號的 X-GM-MSGID；其他帳號為 <see langword="null"/>。</param>
public sealed record DraftRemoteCopy(FolderId Folder, long UidValidity, long Uid, string? GmailMessageId);

/// <summary>一個要加入草稿的附件。</summary>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Source">來源。</param>
public sealed record NewDraftAttachment(string FileName, string ContentType, DraftAttachmentSource Source)
{
    /// <summary>位元組數：已就緒時是實際大小，加入中是預估值（未知時是 0）。</summary>
    public long Size { get; init; }

    /// <summary>已有的內容（內容檔案必須已經完整存在）；有值時直接是就緒。</summary>
    public string? ContentHash { get; init; }

    /// <summary>內嵌圖片的 Content-ID（可以帶角括號，儲存時去掉）。</summary>
    public string? ContentId { get; init; }

    /// <summary>檔案的完整路徑（重新嘗試時再讀一次）。</summary>
    public string? SourcePath { get; init; }

    /// <summary>來源郵件（重新嘗試時再下載一次）。</summary>
    public MessageId? SourceMessage { get; init; }

    /// <summary>來源郵件的 MIME 部分編號；空字串是整封原始郵件。</summary>
    public string? SourceSection { get; init; }
}

/// <summary>一次保存寫入的全部欄位。</summary>
/// <param name="Identity">寄件身分。</param>
/// <param name="Addresses">收件者、副本與密件副本。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Format">內文格式。</param>
/// <param name="Document">編輯器的文件模型（JSON）。</param>
/// <param name="Html">序列化的 HTML。</param>
/// <param name="Text">序列化的純文字。</param>
public sealed record DraftContent(
    IdentityId? Identity,
    DraftAddresses Addresses,
    string Subject,
    DraftFormat Format,
    string Document,
    string Html,
    string Text);

/// <summary>
/// 從伺服器上的一份草稿郵件匯入、成為一份草稿新內容的欄位（採用其他用戶端修改的版本）。
/// </summary>
/// <param name="Identity">依寄件者比對的寄件身分；沒有符合時是帳號身分。</param>
/// <param name="Addresses">收件者、副本與密件副本（取自郵件的標頭）。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Format">內文格式。</param>
/// <param name="ImportHtml">待轉換的匯入 HTML（已消毒）。</param>
/// <param name="BodyHtml">在撰寫檢視轉換之前上傳與摘要使用的 HTML。</param>
/// <param name="BodyText">在撰寫檢視轉換之前上傳與摘要使用的純文字。</param>
public sealed record ImportedDraftContent(
    IdentityId? Identity,
    DraftAddresses Addresses,
    string Subject,
    DraftFormat Format,
    string ImportHtml,
    string BodyHtml,
    string BodyText)
{
    /// <summary>取代草稿原有附件的附件與內嵌圖片，依附件清單的順序。</summary>
    public IReadOnlyList<NewDraftAttachment> Attachments { get; init; } = [];
}

/// <summary>保存的結果：狀態與寫入之後（或衝突時目前）的修訂。</summary>
/// <param name="Status">結果。</param>
/// <param name="Revision">修訂；草稿不存在時是 0。</param>
/// <param name="SavedAt">寫入的時間；沒有寫入時為 <see langword="null"/>。</param>
public readonly record struct DraftSaveOutcome(DraftSaveStatus Status, long Revision, DateTimeOffset? SavedAt);

/// <summary>加入中的附件取得內容之後的結果。</summary>
public enum AttachmentCompletion
{
    /// <summary>已就緒。</summary>
    Ready,

    /// <summary>加入它會讓總和超過上限，改為失敗。</summary>
    TooLarge,

    /// <summary>附件已不是加入中（期間被移除，或草稿已刪除），沒有改變任何資料。</summary>
    Gone,
}

/// <summary>啟動時仍是開啟中、有內容的一份編輯中草稿。</summary>
/// <param name="Draft">草稿。</param>
/// <param name="Account">帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="Subject">主旨。</param>
/// <param name="SavedAt">最後保存的時間。</param>
public sealed record OpenDraftRecovery(DraftId Draft, AccountId Account, DraftKind Kind, string Subject, DateTimeOffset SavedAt);

/// <summary>
/// 一個寫入交易中改變的草稿與改變的部分。草稿儲存在寫入時記錄；以 <c>transaction.State&lt;DraftChangeLog&gt;()</c> 取得，
/// 在交易的工作結束前取出（<see cref="Snapshot"/>），提交之後交給 <see cref="DraftChangeFeed.Publish"/> 通知監看者。
/// </summary>
public sealed class DraftChangeLog
{
    private readonly Dictionary<DraftId, DraftChangeKinds> _changes = [];

    /// <summary>目前記錄的變動。</summary>
    public IReadOnlyDictionary<DraftId, DraftChangeKinds> Changes => _changes;

    /// <summary>複製目前記錄的變動，供提交之後發布。</summary>
    public IReadOnlyDictionary<DraftId, DraftChangeKinds> Snapshot() => new Dictionary<DraftId, DraftChangeKinds>(_changes);

    internal void Record(long draft, DraftChangeKinds kinds)
    {
        var id = new DraftId(draft);
        _changes[id] = _changes.GetValueOrDefault(id) | kinds;
    }
}
