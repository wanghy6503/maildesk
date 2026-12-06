using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Drafts;

/// <summary>
/// 撰寫中應用程式被強制結束之後，草稿可以找回：重新啟動時以通知列出上次沒有正常關閉的草稿，
/// 「開啟」重新開啟它，內容是最後一次儲存的修訂。對真實的 IMAP 伺服器（Dovecot），需要 Docker。
/// 只使用 UI Automation 的樣式，不送出鍵盤或滑鼠輸入。
/// </summary>
public sealed class DraftCrashRecoveryJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_draft_being_written_when_the_app_is_killed_is_offered_and_reopened_with_its_last_saved_content()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "當機", dovecot.Server.Port, smtp);

            // 1. 撰寫一封新信並等它保存
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement window = WaitForComposeWindow(session);
            AutomationElement local = Within(window, "MailDesk.Compose.Status.Local");
            Assert.True(Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout), "The new draft was not saved: " + local.Name);
            Within(window, "MailDesk.Compose.Subject").Patterns.Value.Pattern.SetValue("當機前的草稿");

            // 標題跟隨主旨表示修改已經套用；自動儲存在第一個尚未保存的改變 2 秒後執行，
            // 所以等過這段延遲再確認已儲存，否則可能在修改保存之前就結束了程序
            Assert.True(Wait.UntilTrue(() => window.Name == "當機前的草稿", Timeout), "The edit was not applied: " + window.Name);
            await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            Assert.True(Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout), "The draft was not saved: " + local.Name);

            // 2. 撰寫視窗還開著時強制結束整個程序
            using (Process process = Process.GetProcessById(session.ProcessId))
            {
                process.Kill(entireProcessTree: true);
                Assert.True(process.WaitForExit(Timeout), "The app did not exit after being killed.");
            }
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("crash-before");
            session.Dispose();
            throw;
        }

        // 3. 以同一個設定檔重新啟動：通知列出那份草稿，「開啟」重新開啟它
        using AppSession relaunched = session.Relaunch(OperationJourneyTests.Options());
        session.Dispose();
        try
        {
            AutomationElement notifications = relaunched.FindElement(ShellIds.Notifications, Timeout);
            AutomationElement? open = Wait.Until(
                () => notifications.FindFirstDescendant(condition => condition.ByControlType(ControlType.Button).And(condition.ByName("開啟"))),
                Timeout);
            Assert.True(open is not null, "The recovery notice with an Open action did not appear.");
            Assert.NotNull(notifications.FindFirstDescendant(condition => condition.ByName("有 1 份草稿上次沒有正常關閉")));
            open!.Patterns.Invoke.Pattern.Invoke();

            AutomationElement reopened = WaitForComposeWindow(relaunched);
            AutomationElement subject = Within(reopened, "MailDesk.Compose.Subject");
            Assert.True(
                Wait.UntilTrue(() => subject.Patterns.Value.Pattern.Value.Value == "當機前的草稿", Timeout),
                "The reopened draft lost its subject: " + subject.Patterns.Value.Pattern.Value.Value);
            relaunched.CaptureScreenshot("crash-recovered", reopened);

            reopened.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => ComposeWindows(relaunched).Length == 0, Timeout), "The compose window did not close.");
            Assert.Equal(0, relaunched.Close());
        }
        catch
        {
            relaunched.TryCaptureDiagnosticScreenshot("crash-after");
            throw;
        }
    }

    private static AutomationElement WaitForComposeWindow(AppSession session)
    {
        AutomationElement? window = Wait.Until(() => ComposeWindows(session).FirstOrDefault(), Timeout);
        Assert.True(window is not null, "No compose window appeared.");
        return window!;
    }

    private static AutomationElement[] ComposeWindows(AppSession session) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ComposeWindowId)));

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
            ?? throw new InvalidOperationException($"'{automationId}' is not in the window.");
}
