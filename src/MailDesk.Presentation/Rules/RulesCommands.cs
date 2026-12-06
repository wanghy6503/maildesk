using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Rules;

/// <summary>規則的命令綁定。</summary>
public static class RulesCommands
{
    /// <summary>
    /// 綁定「管理規則」：開啟規則的管理介面，顯示目前檢視所屬的帳號（跨帳號的檢視時是第一個帳號）。
    /// 沒有規則（以範例資料啟動，沒有郵件資料庫）時以 <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="launcher">規則的管理介面；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="currentAccount">目前檢視所屬的帳號；跨帳號的檢視為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, IRulesLauncher? launcher, Func<AccountId?> currentAccount, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(currentAccount);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.ManageRules, _ =>
        {
            if (launcher is null)
            {
                showUnavailableReason(RuleStrings.Get("Unavailable"));
                return;
            }

            launcher.Open(currentAccount());
        });
    }
}
