namespace MailDesk.Core.Mailbox;

/// <summary>使用者連接的一個郵件信箱。</summary>
public sealed record Account
{
    /// <param name="id">識別碼。</param>
    /// <param name="name">顯示名稱。</param>
    /// <param name="address">電子郵件位址。</param>
    /// <param name="identityColor">識別色的索引，1 到 8。</param>
    public Account(AccountId id, string name, string address, int identityColor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(identityColor, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(identityColor, 8);
        Id = id;
        Name = name;
        Address = address;
        IdentityColor = identityColor;
    }

    public AccountId Id { get; }

    public string Name { get; }

    public string Address { get; }

    /// <summary>識別色的索引，1 到 8。</summary>
    public int IdentityColor { get; }

    /// <summary>
    /// 帳號是本機封存：只在這台電腦上，沒有伺服器、位址與同步狀態，郵件由 EML 檔匯入。
    /// 有伺服器的帳號為 <see langword="false"/>。
    /// </summary>
    public bool IsLocalArchive { get; init; }
}

/// <summary>資料夾的用途。</summary>
public enum FolderRole
{
    General,
    Inbox,
    Sent,
    Drafts,
    Trash,
    Archive,
    Junk,
}

/// <summary>一個資料夾或檢視中的討論串數量：未讀的與全部的。</summary>
public readonly record struct FolderCounts(int Unread, int Total);

/// <summary>資料夾樹中的一個資料夾或標籤。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Name">顯示名稱。</param>
/// <param name="Role">用途；使用者自建的資料夾與標籤是 <see cref="FolderRole.General"/>。</param>
/// <param name="IsLabel">是標籤而不是資料夾：一封郵件可以同時有多個標籤。</param>
/// <param name="Counts">其中的討論串數量。</param>
/// <param name="Children">子資料夾，依顯示順序排列。</param>
public sealed record MailFolder(
    FolderId Id,
    string Name,
    FolderRole Role,
    bool IsLabel,
    FolderCounts Counts,
    IReadOnlyList<MailFolder> Children);

/// <summary>一個帳號與它的資料夾樹。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Folders">最上層的資料夾，依顯示順序排列。</param>
public sealed record AccountFolders(Account Account, IReadOnlyList<MailFolder> Folders);

/// <summary>導覽所需的全部資料：帳號、各帳號的資料夾樹與跨帳號檢視的計數。</summary>
/// <param name="Accounts">帳號，依顯示順序排列；沒有任何帳號時是空的。</param>
/// <param name="CrossAccountCounts">
/// 跨帳號檢視（統一收件匣、星號、草稿、寄件備份、所有郵件、稍後處理、提醒）的計數；沒有列出的種類視為零。
/// 統一收件匣（與各帳號的收件匣）不含稍後處理中的討論串；稍後處理與提醒的全部數量是它們的討論串數。
/// </param>
public sealed record MailboxDirectory(
    IReadOnlyList<AccountFolders> Accounts,
    IReadOnlyDictionary<MailboxViewKind, FolderCounts> CrossAccountCounts);

/// <summary>帳號、資料夾樹與計數的讀取介面。</summary>
public interface IMailboxDirectory
{
    /// <summary>取得目前的快照。</summary>
    ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 帳號、資料夾或計數改變時引發，訂閱者再以 <see cref="GetAsync"/> 取得新的快照。
    /// 可能在任何執行緒上引發。
    /// </summary>
    event EventHandler? Changed;
}
