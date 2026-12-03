using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>伺服器上的一個項目在本機怎麼處理。</summary>
public enum FolderTreatment
{
    /// <summary>建立為資料夾（<see cref="CollectionKind.Folder"/>）並同步其中的郵件。</summary>
    Synced,

    /// <summary>使用標籤的帳號中的標籤：建立為 <see cref="CollectionKind.Label"/>，不開啟、不同步；郵件的標籤取自 X-GM-LABELS。</summary>
    Label,

    /// <summary>
    /// 不建立、不同步：內容與其他資料夾重複的虛擬資料夾（不使用標籤的帳號的 <c>\All</c>、<c>\Flagged</c>；
    /// 使用標籤的帳號的 <c>\Flagged</c>，星號由旗標表達）。
    /// </summary>
    Ignored,
}

/// <summary>Gmail 的系統標籤：X-GM-LABELS 以這些值表示，資料夾清單以屬性標示對應的項目。</summary>
public enum GmailSystemLabel
{
    /// <summary>收件匣（X-GM-LABELS 的 <c>\Inbox</c>，資料夾清單的 <c>INBOX</c>）。</summary>
    Inbox,

    /// <summary>寄件備份（<c>\Sent</c>）。</summary>
    Sent,

    /// <summary>草稿（X-GM-LABELS 的 <c>\Draft</c>，資料夾清單的 <c>\Drafts</c>）。</summary>
    Drafts,

    /// <summary>重要（<c>\Important</c>）；是一般角色的標籤。</summary>
    Important,
}

/// <summary>伺服器上可以選取的一個資料夾或標籤。</summary>
public sealed record RemoteFolder
{
    /// <summary>完整路徑，已解碼的 Unicode；開啟資料夾與取得狀態時以它指定。</summary>
    public required string Path { get; init; }

    /// <summary>階層的分隔字元；伺服器沒有階層時為 <see langword="null"/>。</summary>
    public char? Delimiter { get; init; }

    public required FolderTreatment Treatment { get; init; }

    /// <summary>
    /// 偵測到的角色。交給儲存的角色規則：已被同一帳號的其他集合佔用時改為一般，使用者指定的角色不被覆蓋。
    /// </summary>
    public required CollectionRole Role { get; init; }

    /// <summary>使用標籤的帳號中，這個項目代表的系統標籤；X-GM-LABELS 的系統值以它找到對應的標籤。</summary>
    public GmailSystemLabel? SystemLabel { get; init; }

    /// <summary>
    /// 列出資料夾時一併取得的狀態（伺服器有 LIST-STATUS 時）；沒有時為 <see langword="null"/>。
    /// 其中的 UIDNEXT 沒有回報或不是正數時為 <see langword="null"/>，未讀數一定有值。
    /// </summary>
    public FolderServerState? Status { get; init; }
}

/// <summary>列出資料夾的結果。</summary>
/// <param name="Folders">可以選取的所有項目（不只訂閱的），依伺服器列出的順序；同一個路徑只出現一次。</param>
/// <param name="UsesLabels">帳號使用標籤（伺服器宣告 X-GM-EXT-1）。</param>
public sealed record FolderListing(IReadOnlyList<RemoteFolder> Folders, bool UsesLabels);
