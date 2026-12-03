using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>帳號的供應者種類。是否使用標籤不由它推測，而由伺服器宣告的能力決定。</summary>
public enum AccountProvider
{
    Imap,
    Gmail,
    Microsoft,
}

/// <summary>新增帳號所需的資料。</summary>
/// <param name="Address">帳號的電子郵件位址。</param>
/// <param name="DisplayName">顯示名稱。</param>
/// <param name="Provider">供應者種類。</param>
public sealed record NewAccount(string Address, string DisplayName, AccountProvider Provider);

/// <summary>伺服器上的集合種類。檢視集合只存在本機，由帳號建立時一併產生，不經由這裡寫入。</summary>
public enum CollectionKind
{
    /// <summary>伺服器上的資料夾（IMAP mailbox）。使用標籤的帳號只有所有郵件、垃圾郵件與垃圾桶三個。</summary>
    Folder,

    /// <summary>使用標籤的帳號中的標籤。</summary>
    Label,
}

/// <summary>資料夾或標籤的角色。同一帳號內，一般以外的每個角色最多屬於一個集合。</summary>
public enum CollectionRole
{
    General,
    Inbox,
    Drafts,
    Sent,
    Archive,

    /// <summary>Gmail 的所有郵件；只有使用標籤的帳號的資料夾可以有這個角色。</summary>
    All,
    Junk,
    Trash,
}

/// <summary>副本的旗標，數值與資料庫中的位元相同。</summary>
[Flags]
public enum PlacementFlagSet
{
    None = 0,
    Seen = 1,
    Flagged = 2,
    Draft = 4,
    Answered = 8,
    Forwarded = 16,
}

/// <summary>MIME 部分的角色，由同步依 MIME 結構判定。</summary>
public enum PartRole
{
    /// <summary>要顯示的文字部分。</summary>
    Body,

    /// <summary>被內文參照的資源。</summary>
    Inline,
    Attachment,
    Other,
}

/// <summary>郵件結構中的一個 MIME 部分。內容另以 <see cref="MailStore.WritePartContent"/> 寫入。</summary>
/// <param name="Section">IMAP 的部分編號，例如 <c>1</c>、<c>1.2</c>。</param>
/// <param name="ContentType">內容類型，例如 <c>text/plain</c>。</param>
/// <param name="Role">角色。</param>
public sealed record MessagePart(string Section, string ContentType, PartRole Role)
{
    public string? Charset { get; init; }

    public string? FileName { get; init; }

    public string? ContentId { get; init; }

    /// <summary>依傳輸編碼推算的解碼後大小；內容寫入後改為實際的位元組數。</summary>
    public long? Size { get; init; }

    /// <summary>
    /// 傳輸編碼（Content-Transfer-Encoding，小寫）；沒有宣告時為 <see langword="null"/>。
    /// 按部分下載取得的是尚未解碼的位元組，下載時依它解碼後才寫入內容檔案。
    /// </summary>
    public string? TransferEncoding { get; init; }
}

/// <summary>郵件標頭中的位址。</summary>
public sealed record MessageAddresses
{
    public static readonly MessageAddresses Empty = new();

    public IReadOnlyList<EmailAddress> From { get; init; } = [];

    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];

    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    public IReadOnlyList<EmailAddress> ReplyTo { get; init; } = [];
}

/// <summary>同步取得的一封郵件。文字都是解碼後的 Unicode。</summary>
public sealed record IncomingMessage
{
    /// <summary>提供者的郵件識別（Gmail 的 X-GM-MSGID，十進位字串）；只有使用標籤的帳號用它計算識別鍵。</summary>
    public string? ProviderMessageId { get; init; }

    /// <summary>提供者的討論串識別（Gmail 的 X-GM-THRID，十進位字串）；只有使用標籤的帳號用它歸入討論串。</summary>
    public string? ProviderThreadId { get; init; }

    /// <summary>Message-ID 標頭，可以帶角括號。</summary>
    public string? MessageIdHeader { get; init; }

    /// <summary>In-Reply-To 標頭的值，依標頭中的順序。</summary>
    public IReadOnlyList<string> InReplyTo { get; init; } = [];

    /// <summary>References 標頭的值，依標頭中的順序。</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    public string Subject { get; init; } = string.Empty;

    public MessageAddresses Addresses { get; init; } = MessageAddresses.Empty;

    /// <summary>Date 標頭；沒有或無法解析時為 <see langword="null"/>。</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>這份副本在伺服器上的接收時間（IMAP 的 INTERNALDATE）。</summary>
    public DateTimeOffset? ReceivedAt { get; init; }

    /// <summary>伺服器回報的郵件大小（位元組）。</summary>
    public long? Size { get; init; }

    /// <summary>MIME 結構；部分編號在同一封郵件內不可重複。</summary>
    public IReadOnlyList<MessagePart> Parts { get; init; } = [];

    /// <summary>List-Unsubscribe 標頭展開折行後的原始值；沒有這個標頭時為 <see langword="null"/>。只在建立郵件時寫入。</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>List-Unsubscribe-Post 標頭展開折行後的原始值；沒有這個標頭時為 <see langword="null"/>。只在建立郵件時寫入。</summary>
    public string? ListUnsubscribePost { get; init; }
}

/// <summary>寫入郵件的結果。</summary>
/// <param name="Id">郵件的識別碼。</param>
/// <param name="Thread">所屬的討論串。</param>
/// <param name="Created">這次寫入建立了郵件；否則是同一帳號已有相同識別鍵的郵件，內容沒有被改變。</param>
public readonly record struct StoredMessage(MessageId Id, ThreadId Thread, bool Created);

/// <summary>移除內容參照（清除或快取回收）的結果。</summary>
/// <param name="MessageCount">處理的郵件數；等於批次上限時可能還有更多。</param>
/// <param name="UnreferencedHashes">
/// 這次移除之後不再被任何郵件參照的內容雜湊。內容檔案區刪除它們之前，仍要確認沒有其他來源參照。
/// </param>
public sealed record ContentRelease(int MessageCount, IReadOnlyList<string> UnreferencedHashes);
