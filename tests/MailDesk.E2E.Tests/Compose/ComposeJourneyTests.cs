using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Compose;

/// <summary>
/// 撰寫介面的旅程，對真實的 IMAP 伺服器（Dovecot）：回覆草稿內嵌在閱讀區下方的建立、編輯、關閉與重開（內容保留），
/// 新信開在獨立視窗（標題跟隨主旨），以及鍵盤的 Tab 在欄位與編輯器之間移動。需要 Docker。
/// </summary>
/// <remarks>
/// 前兩個旅程只使用 UI Automation 的樣式（叫用、設定數值、關閉視窗），不送出鍵盤或滑鼠輸入；
/// 鍵盤的路徑需要前景，標為只在明確要求時執行。
/// </remarks>
public sealed class ComposeJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private const string InlineComposeId = "MailDesk.InlineCompose";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task C01_a_reply_draft_is_created_inline_edited_closed_and_reopened_with_its_content()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("c01", "撰寫回覆", account, 1), _cancellationToken);
        }

        string subject = OperationJourneyTests.Subject("撰寫回覆", 1);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "撰寫", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [subject]);
            OperationJourneyTests.OpenRow(shell, subject);

            // 1. 回覆內嵌在閱讀區下方：收件者已帶入，主旨欄預設收起
            OperationJourneyTests.InvokeCommand(session, "mail.reply");
            // 承載內嵌撰寫區的容器沒有輔助介面，以「撰寫檢視在主視窗之中」判斷它是內嵌的
            Assert.True(
                Wait.UntilTrue(() => session.MainWindow.FindFirstDescendant(condition => condition.ByAutomationId("MailDesk.Compose")) is not null, Timeout),
                "The reply did not open inline below the thread.");
            Assert.Null(session.TryFindElement("MailDesk.Compose.Subject", TimeSpan.FromMilliseconds(500)));
            Assert.Empty(session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
                condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ComposeWindowId))));

            // 2. 展開主旨並修改它（使用者的修改，草稿不再是未修改）
            session.FindElement("MailDesk.Compose.ShowSubject").Patterns.Invoke.Pattern.Invoke();
            AutomationElement subjectBox = session.FindElement("MailDesk.Compose.Subject");
            subjectBox.Patterns.Value.Pattern.SetValue("Re: 修改過的回覆");
            AutomationElement local = session.FindElement("MailDesk.Compose.Status.Local");
            Assert.True(
                Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout),
                "The edited reply was not saved: " + local.Name);
            shell.Capture("c01-inline-reply", "MailDesk.Compose");

            // 3. 關閉：撰寫區收起
            session.FindElement("MailDesk.Compose.Close").Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.Compose", TimeSpan.FromMilliseconds(300)) is null, Timeout),
                "The inline compose did not close.");

            // 4. 再按一次回覆：開啟同一份草稿，內容保留
            OperationJourneyTests.InvokeCommand(session, "mail.reply");
            session.FindElement("MailDesk.Compose.ShowSubject", Timeout).Patterns.Invoke.Pattern.Invoke();
            AutomationElement reopened = session.FindElement("MailDesk.Compose.Subject");
            Assert.True(
                Wait.UntilTrue(() => reopened.Patterns.Value.Pattern.Value.Value == "Re: 修改過的回覆", Timeout),
                "The reopened reply lost its subject: " + reopened.Patterns.Value.Pattern.Value.Value);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("c01");
            throw;
        }
    }

    [Fact]
    public async Task C02_a_new_message_opens_in_its_own_window_titled_by_its_subject()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "新信", dovecot.Server.Port, smtp);

            // 1. 新信一律開在獨立視窗，標題是「新郵件」；閱讀區沒有內嵌的撰寫區
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement window = WaitForComposeWindow(session);
            Assert.Equal("新郵件", window.Name);
            Assert.True(session.TryFindElement(InlineComposeId, TimeSpan.FromMilliseconds(300)) is not { } area || area.Properties.IsOffscreen.ValueOrDefault);

            // 2. 主旨改變時標題跟著改變
            AutomationElement subject = Within(window, "MailDesk.Compose.Subject");
            subject.Patterns.Value.Pattern.SetValue("獨立視窗的新信");
            Assert.True(Wait.UntilTrue(() => window.Name == "獨立視窗的新信", Timeout), "The window title did not follow the subject: " + window.Name);
            AutomationElement local = Within(window, "MailDesk.Compose.Status.Local");
            Assert.True(Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout), "The new message was not saved: " + local.Name);
            session.CaptureScreenshot("c02-compose-window", window);

            // 3. 關閉視窗：保存後關閉
            window.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => ComposeWindows(session).Length == 0, Timeout), "The compose window did not close.");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("c02");
            throw;
        }
    }

    [Fact(Explicit = true)]
    public async Task C03_tab_moves_through_the_fields_into_the_editor_and_shift_tab_comes_back()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "鍵盤撰寫", dovecot.Server.Port, smtp);
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement window = WaitForComposeWindow(session);
            nint handle = window.Properties.NativeWindowHandle.Value;
            if (!KeyboardInput.TryBringToForeground(handle, ForegroundTimeout))
            {
                throw new ForegroundLostException("The compose window could not be brought to the foreground; the keyboard path was not run.");
            }

            // 收件者是空的：初始焦點在收件者欄位
            Assert.True(Wait.UntilTrue(() => IsWithin(session, "MailDesk.Compose.To"), Timeout), "The initial focus was not in the To field.");

            // Tab：收件者 → 主旨 → 工具列 → 內文
            List<string> visited = [];
            for (int i = 0; i < 6 && !IsWithin(session, "MailDesk.Compose.Editor"); i++)
            {
                KeyboardInput.Press(handle, KeyboardInput.Tab);
                Shell.Settle();
                visited.Add(FocusedId(session));
            }

            Assert.True(IsWithin(session, "MailDesk.Compose.Editor"), "Tab did not reach the editor: " + string.Join(" > ", visited));
            int subjectAt = visited.FindIndex(id => id == "MailDesk.Compose.Subject");
            Assert.True(subjectAt >= 0, "Tab skipped the subject: " + string.Join(" > ", visited));

            // Shift+Tab 在內文開頭交還主機的欄位：工具列最後一個按鈕，也就是工具列右端的「AI」（有 AI 撰寫助手時）或格式按鈕；
            // 工具列的容器沒有輔助介面，所以以按鈕的識別碼判斷
            KeyboardInput.PressChord(handle, KeyboardInput.Shift, KeyboardInput.Tab);
            Assert.True(
                Wait.UntilTrue(() => !IsWithin(session, "MailDesk.Compose.Editor") && (IsWithin(session, "MailDesk.Compose.Toolbar") || FocusedId(session) is "MailDesk.Compose.Ai" || FocusedId(session).StartsWith("format.", StringComparison.Ordinal)), Timeout),
                "Shift+Tab did not return from the editor to the toolbar: " + FocusedId(session));

            window.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => ComposeWindows(session).Length == 0, Timeout), "The compose window did not close.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("c03");
            throw;
        }
    }

    private static AutomationElement WaitForComposeWindow(AppSession session)
    {
        AutomationElement? window = Wait.Until(() => ComposeWindows(session).FirstOrDefault(), Timeout);
        Assert.True(window is not null, "No compose window appeared.");
        Assert.Single(ComposeWindows(session));
        return window!;
    }

    private static AutomationElement[] ComposeWindows(AppSession session) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ComposeWindowId)));

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
            ?? throw new InvalidOperationException($"'{automationId}' is not in the compose window.");

    private static string FocusedId(AppSession session) =>
        session.FocusedElement() is { } focused ? focused.Properties.AutomationId.ValueOrDefault ?? string.Empty : string.Empty;

    /// <summary>鍵盤焦點在指定識別碼的元素或它的子孫之中。</summary>
    private static bool IsWithin(AppSession session, string automationId) =>
        session.FocusedElement() is { } focused
        && session.AncestorsOf(focused).Any(element => element.Properties.AutomationId.ValueOrDefault == automationId);
}
