using MailDesk.Core.Compose;

namespace MailDesk.Core.Mailbox;

/// <summary>一封郵件的內文是否已在本機。</summary>
public enum BodyAvailability
{
    /// <summary>只下載了標頭。</summary>
    HeadersOnly,

    /// <summary>內文已可顯示。</summary>
    Available,
}

/// <summary>附件的中繼資料；內容另外下載。</summary>
/// <param name="FileName">檔名。</param>
/// <param name="Size">位元組數。</param>
/// <param name="ContentType">MIME 類型。</param>
public sealed record AttachmentInfo(string FileName, long Size, string ContentType)
{
    /// <summary>MIME 部分編號；下載與開啟以它指定部分。沒有時（舊的讀取來源）為空字串。</summary>
    public string Section { get; init; } = string.Empty;

    /// <summary>內容是否已在本機。</summary>
    public bool IsDownloaded { get; init; }

    /// <summary>附件是另一封郵件（`message/rfc822` 或 `message/global`）。</summary>
    public bool IsMessage { get; init; }

    /// <summary>
    /// 附件部分宣告的字元集；沒有宣告、或讀取來源沒有提供時為 <see langword="null"/>（文字預覽改向郵件儲存查詢，再沒有時依內文的偵測規則）。
    /// 開啟的郵件檔不在郵件儲存中，所以只能由它提供。
    /// </summary>
    public string? Charset { get; init; }
}

/// <summary>討論串中的一封郵件。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="From">寄件者。</param>
/// <param name="To">收件者。</param>
/// <param name="Cc">副本收件者。</param>
/// <param name="Date">郵件的時間。</param>
/// <param name="IsUnread">未讀。</param>
/// <param name="IsDraft">尚未寄出的草稿。</param>
/// <param name="Attachments">附件。</param>
/// <param name="Body">內文是否已可顯示。</param>
public sealed record ThreadMessage(
    MessageId Id,
    EmailAddress From,
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    DateTimeOffset Date,
    bool IsUnread,
    bool IsDraft,
    IReadOnlyList<AttachmentInfo> Attachments,
    BodyAvailability Body)
{
    /// <summary>回覆至；沒有時是空的。</summary>
    public IReadOnlyList<EmailAddress> ReplyTo { get; init; } = [];

    /// <summary>密件副本（只有帳號自己寄出的郵件可能有）。</summary>
    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    /// <summary>In-Reply-To 的最後一個識別（含角括號）；沒有時為 <see langword="null"/>。</summary>
    public string? InReplyTo { get; init; }

    /// <summary>這封郵件自己的 Message-ID（含角括號）；沒有時為 <see langword="null"/>。</summary>
    public string? MessageIdHeader { get; init; }

    /// <summary>內文摘要（摺疊的卡片顯示它的第一行）。</summary>
    public string Snippet { get; init; } = string.Empty;

    /// <summary>至少有一份副本在垃圾郵件中。</summary>
    public bool HasJunkPlacement { get; init; }

    /// <summary>所有副本都在垃圾郵件或垃圾桶。</summary>
    public bool OnlyInJunkOrTrash { get; init; }

    /// <summary>郵件所在的資料夾與標籤的顯示名稱（依介面語言的角色名稱）。</summary>
    public IReadOnlyList<string> Locations { get; init; } = [];

    /// <summary>
    /// 郵件所在的資料夾與標籤的識別碼（依投影，不重複）。顯示名稱可能重複或與資料夾窗格的名稱不同，
    /// 要判斷郵件是否在某個集合中時用它。
    /// </summary>
    public IReadOnlyList<FolderId> Collections { get; init; } = [];

    /// <summary>
    /// 這封郵件是一份編輯中草稿的本機草稿郵件時，那份草稿的識別碼；其他郵件（包含伺服器上的草稿郵件）為 <see langword="null"/>。
    /// 本機草稿郵件沒有 MIME 部分，閱讀區以草稿卡片顯示它（繼續編輯、捨棄），不下載也不顯示內文。
    /// </summary>
    public DraftId? Draft { get; init; }

    /// <summary><c>List-Unsubscribe</c> 標頭展開折行後的原始值；沒有這個標頭時為 <see langword="null"/>。</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary><c>List-Unsubscribe-Post</c> 標頭展開折行後的原始值；沒有這個標頭時為 <see langword="null"/>。</summary>
    public string? ListUnsubscribePost { get; init; }
}

/// <summary>討論串的郵件帶有的一個標籤（使用標籤的帳號）。</summary>
/// <param name="Id">標籤的識別碼。</param>
/// <param name="Name">顯示名稱；有角色的標籤是依介面語言的角色名稱。</param>
/// <param name="Role">用途；使用者自建的標籤是 <see cref="FolderRole.General"/>。</param>
public sealed record ThreadLabel(FolderId Id, string Name, FolderRole Role);

/// <summary>一個討論串的內容。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Subject">主旨；沒有主旨時是空字串。</param>
/// <param name="Messages">郵件，依時間由舊到新排列。</param>
public sealed record ThreadContent(ThreadId Id, AccountId Account, string Subject, IReadOnlyList<ThreadMessage> Messages)
{
    /// <summary>
    /// 討論串在本機封存中：郵件只在這台電腦上，不能回覆或轉寄（本機封存沒有寄件身分），可以上傳到有伺服器的帳號。
    /// </summary>
    public bool IsLocalArchive { get; init; }

    /// <summary>
    /// 討論串的郵件帶有的標籤，不重複，依識別碼排列：只計有副本在所有郵件中的郵件（與成員關係的規則相同），
    /// 依套上未完成操作之後的有效標籤。不使用標籤的帳號、或讀取來源沒有提供時是空的。
    /// 標頭要排除哪些（目前檢視的標籤、不顯示的系統標籤）由介面決定。
    /// </summary>
    public IReadOnlyList<ThreadLabel> Labels { get; init; } = [];
}

/// <summary>內文的格式。</summary>
public enum MessageBodyFormat
{
    PlainText,
    Html,
}

/// <summary>一封郵件可顯示的內文。</summary>
/// <param name="Message">郵件的識別碼。</param>
/// <param name="Content">內文。</param>
/// <param name="Format">格式。</param>
public sealed record MessageBody(MessageId Message, string Content, MessageBodyFormat Format);

/// <summary>討論串內容與郵件內文的讀取介面。</summary>
public interface IThreadReader
{
    /// <summary>取得討論串的郵件清單；討論串不存在時為 <see langword="null"/>。</summary>
    ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>取得一封郵件可顯示的內文；郵件不存在或內文尚未下載時為 <see langword="null"/>。</summary>
    ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken);
}
