using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Maintenance;

/// <summary>
/// 一個擁有逐帳號設定（以帳號識別碼為鍵保存在設定檔中）的區段的清理者。每個這樣的區段由它的擁有者登錄一個清理者，
/// 移除帳號之後與啟動後的背景清理都以同一組清理者移除已不存在的帳號的設定。
/// </summary>
/// <remarks>
/// <para>
/// 帳號識別碼在同一個郵件資料庫中不會重複使用；但郵件資料庫重新建立而設定檔保留時，新帳號會從 1 開始編號，
/// 留在設定檔中的舊設定就會套到不相干的新帳號上。所以清理一律以「目前存在的帳號」為準，移除其他所有帳號的設定。
/// </para>
/// <para>
/// 實作必須經由區段的擁有者服務修改（擁有者在記憶體中保留一份設定，直接改寫設定檔會在它下一次保存時被覆蓋回去）；
/// 沒有要移除的項目時不得寫入設定檔；無法解讀的設定保持原樣。可以從任何執行緒呼叫。
/// </para>
/// </remarks>
public interface IAccountSettingsCleaner
{
    /// <summary>移除不在 <paramref name="existingAccounts"/> 之中的帳號的設定，其他帳號與全域的設定不變。</summary>
    /// <param name="existingAccounts">郵件資料庫中目前存在的所有帳號（含本機封存帳號）。</param>
    /// <remarks>保存設定檔失敗時擲出設定檔儲存的例外（例如 <see cref="IOException"/>），記憶體中的設定維持原狀。</remarks>
    void RetainOnly(IReadOnlySet<AccountId> existingAccounts);
}

/// <summary>
/// 移除帳號之前要讓使用者知道的影響：這些資料與設定會隨帳號一起移除。
/// </summary>
/// <param name="Account">帳號。</param>
/// <param name="DisplayName">帳號的顯示名稱。</param>
/// <param name="Address">帳號的電子郵件位址；本機封存帳號是空字串。</param>
/// <param name="IsLocalArchive">帳號是本機封存：它的郵件只在這台電腦上，移除之後永久消失。</param>
/// <param name="Drafts">編輯中的草稿數。</param>
/// <param name="Outbox">待寄匣中這個帳號的寄送數，所有狀態合計。</param>
/// <param name="ScheduledOutbox">其中排程中（延後寄送，或送出前倒數中）的寄送數。</param>
/// <param name="LocalSchedules">這個帳號的本機排程中等待中或已錯過的數量（延後寄送、稍後處理、未回覆提醒）。</param>
/// <param name="Rules">這個帳號的規則數。</param>
/// <param name="SmartTriageEnabled">這個帳號啟用了智慧整理。</param>
/// <param name="AssistantAccess">AI 助手的信箱存取授權包含這個帳號。</param>
/// <param name="McpAccess">MCP 伺服器的信箱存取授權包含這個帳號。</param>
/// <param name="LocalArchiveMessages">本機封存帳號的郵件數；其他帳號是 0。</param>
public sealed record AccountRemovalImpact(
    AccountId Account,
    string DisplayName,
    string Address,
    bool IsLocalArchive,
    int Drafts,
    int Outbox,
    int ScheduledOutbox,
    int LocalSchedules,
    int Rules,
    bool SmartTriageEnabled,
    bool AssistantAccess,
    bool McpAccess,
    int LocalArchiveMessages);

/// <summary>
/// 移除帳號的流程：先讀出影響讓使用者確認，再移除帳號與它的所有本機資料、這個帳號的本機排程，
/// 以及以帳號識別碼保存在設定檔中的設定。帳號的右鍵選單與設定中心的帳號頁都經由它。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IAccountRemoval
{
    /// <summary>讀出移除這個帳號會影響的項目與數量；帳號不存在時為 <see langword="null"/>。只讀取本機資料，不連線。</summary>
    Task<AccountRemovalImpact?> GetImpactAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>
    /// 移除帳號：經 <see cref="IAccountUseCases.RemoveAccountAsync"/> 刪除帳號與它的所有資料（停止同步、撤銷授權、刪除機密與不再被參照的內容檔案），
    /// 再刪除只屬於它的本機排程，最後以所有 <see cref="IAccountSettingsCleaner"/> 移除已不存在的帳號的設定。
    /// 其他帳號的資料、設定與共用的內容檔案不受影響。開始之後不能取消。
    /// 還原後的暫停期間照常可以執行，只動本機資料，不連線（不撤銷授權）。
    /// </summary>
    /// <returns>帳號不存在時 <see cref="AccountRemovalResult.Removed"/> 為 <see langword="false"/>，不做任何事。</returns>
    /// <remarks>帳號刪除之後的設定清理失敗只記錄在日誌，結果仍是已移除；啟動後的背景清理會再試一次。</remarks>
    Task<AccountRemovalResult> RemoveAsync(AccountId account);
}
