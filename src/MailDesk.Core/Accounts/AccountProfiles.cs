using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Accounts;

/// <summary>帳號在設定介面上需要的資料：名稱、位址、識別色與使用者可以切換的狀態。不含連線設定與機密。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="DisplayName">顯示名稱；可以是空字串（介面改以位址顯示）。</param>
/// <param name="Address">電子郵件位址；本機封存是空字串。</param>
/// <param name="IdentityColor">識別色的索引，1 到 8。</param>
/// <param name="IsLocalArchive">帳號是本機封存（沒有伺服器）。</param>
/// <param name="Enabled">帳號是否啟用；停用的帳號不同步。</param>
/// <param name="SendingPaused">帳號的寄件是否暫停。</param>
public sealed record AccountProfile(
    AccountId Id,
    string DisplayName,
    string Address,
    int IdentityColor,
    bool IsLocalArchive,
    bool Enabled,
    bool SendingPaused);

/// <summary>
/// 帳號的設定資料的讀取，依帳號的排列順序。改變時帳號目錄（<see cref="IMailboxDirectory.Changed"/>）會通知；寄件暫停的改變由寄送的讀取通知。
/// 所有方法都可以從任何執行緒呼叫，讀取走唯讀連線。
/// </summary>
public interface IAccountProfiles
{
    /// <summary>所有帳號（含本機封存），依排列順序；沒有帳號時是空的。</summary>
    Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default);
}
