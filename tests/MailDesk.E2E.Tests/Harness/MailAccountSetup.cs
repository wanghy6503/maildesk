using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>以帳號新增精靈的手動設定新增帳號；只用 UI Automation 的設定數值與叫用，不送按鍵、不搶前景。</summary>
internal static class MailAccountSetup
{
    // Dovecot 與代理都只監聽本機的 IPv4 位址
    public const string Loopback = "127.0.0.1";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 新增一個帳號：收信伺服器是 <paramref name="imapPort"/>（通常是記錄逐字稿的代理），寄信伺服器是腳本化的 SMTP（只做登入檢查）。
    /// 還沒有任何帳號時從清單的空狀態開啟精靈，否則從資料夾窗格的「新增帳號」。
    /// </summary>
    public static void Add(AppSession session, ImapTestAccount account, string displayName, int imapPort, ScriptedSmtpServer smtp, bool first = true)
    {
        var wizard = new WizardAutomation(session);
        string entry = first ? WizardIds.EmptyStateAddAccount : WizardIds.FolderPaneAddAccount;
        session.FindElement(entry, TimeSpan.FromSeconds(30)).Patterns.Invoke.Pattern.Invoke();
        wizard.WaitForStep("Address");
        wizard.SetText(WizardIds.Address, account.UserName);
        wizard.SetText(WizardIds.DisplayName, displayName);
        wizard.Invoke(WizardIds.Next);
        wizard.WaitForStep("ManualSettings");
        wizard.SetServer("Incoming", Loopback, imapPort);
        wizard.SetServer("Outgoing", smtp.Host, smtp.Port);
        wizard.SetText(WizardIds.Password, account.Password);
        wizard.Invoke(WizardIds.Submit);
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, CheckTimeout),
            "The wizard did not close after the check: " + wizard.Describe());
    }
}
