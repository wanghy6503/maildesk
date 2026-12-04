using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 郵件操作的鍵盤路徑，對真實的 IMAP 伺服器（Dovecot）：前導項目上的快速動作、右鍵選單鍵、移動選擇器
/// （Ctrl+Shift+V、輸入、Enter、關閉後焦點回到清單）與 Ctrl+Z 復原，並以 IMAP 查詢伺服器上的結果。需要 Docker。
/// </summary>
/// <remarks>
/// 需要真正的鍵盤輸入與前景，在有人使用的桌面上會打斷對方，所以標為明確執行（<c>--explicit only</c>）。
/// 只在開始時要求一次前景；每送出一個按鍵之前都確認前景仍然是受測視窗，不是時立刻停止並標為無法驗證。
/// 文字以 Unicode 字元事件輸入，不經過輸入法。
/// </remarks>
public sealed class OperationKeyboardTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string Project = "專案";

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task J01_by_keyboard_moves_with_the_picker_returns_focus_and_undoes_with_ctrl_z()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync(Project, _cancellationToken);
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("j01k", "鍵盤整理", account, 4), _cancellationToken);
        }

        // 清單由新到舊：四、三、二、一
        string third = OperationJourneyTests.Subject("鍵盤整理", 3);
        string second = OperationJourneyTests.Subject("鍵盤整理", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "鍵盤", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [.. Enumerable.Range(1, 4).Select(index => OperationJourneyTests.Subject("鍵盤整理", index))]);
            WaitForFolder(session);
            OperationJourneyTests.OpenRow(shell, third);

            RequireForeground(session);
            FocusList(session, shell);

            // 前導項目上顯示快速動作（清單擁有焦點時），不可用的按鈕仍然列出
            AutomationElement lead = OperationJourneyTests.RowNamed(shell, third)!;
            Assert.True(
                Wait.UntilTrue(() => lead.FindFirstDescendant(condition => condition.ByAutomationId("mail.archive")) is { } button && !button.Properties.IsOffscreen.ValueOrDefault, Timeout),
                "The lead row did not show its quick actions while the list had focus.");

            // 右鍵選單鍵：作用對象是選取，不可用的項目帶著原因；Esc 關閉後焦點留在清單
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Apps);
            AutomationElement label = session.FindElement("mail.label", Timeout);
            Assert.Equal("選取的郵件都不屬於使用標籤的帳號", label.Properties.HelpText.ValueOrDefault);
            Assert.NotNull(session.TryFindElement("list.open", TimeSpan.FromSeconds(1)));
            shell.Capture("keyboard-row-menu", "mail.label");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("list.open", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The row menu stayed open after Esc.");
            Assert.Equal("List", shell.FocusedRegion());

            // 移動選擇器：Ctrl+Shift+V 開啟，焦點在搜尋框；輸入名稱、Enter 移動；關閉後焦點回到清單，選取前進
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.Shift, KeyboardInput.V);
            session.FindElement("MailDesk.MovePicker", Timeout);
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault == "MailDesk.MovePicker.Search", Timeout),
                "The search box of the move picker did not get the keyboard focus.");
            KeyboardInput.TypeText(session.MainWindowHandle, Project);
            AutomationElement targets = session.FindElement("MailDesk.MovePicker.Targets");
            Assert.True(
                Wait.UntilTrue(() => targets.FindAllChildren() is [var only] && only.Name.Contains(Project, StringComparison.Ordinal), Timeout),
                "The picker did not narrow down to the folder: " + string.Join(" | ", targets.FindAllChildren().Select(item => item.Name)));
            shell.Capture("keyboard-move-picker", "MailDesk.MovePicker");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);

            Assert.True(Wait.UntilTrue(() => session.TryFindElement("MailDesk.MovePicker", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The move picker stayed open.");
            OperationJourneyTests.AssertToast(session, "已移動 1 個討論串", withUndo: true);
            OperationJourneyTests.AssertSelectedAndShown(shell, second);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "List", Timeout), $"The focus went to {shell.FocusedRegion()} after the picker closed.");
            await WaitForServerAsync(account, Project, state => ServerMailbox.Contains(state, OperationJourneyTests.Id("j01k", 3)), "move: in the folder");
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("j01k", 3)), "move: out of the inbox");

            // Ctrl+Z：復原最近的批次，伺服器上移回收件匣
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.Z);
            OperationJourneyTests.AssertToast(session, "已復原 1 個討論串的移動", withUndo: false);
            await WaitForServerAsync(account, "INBOX", state => ServerMailbox.Contains(state, OperationJourneyTests.Id("j01k", 3)), "undo: back in the inbox");
            await WaitForServerAsync(account, Project, state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("j01k", 3)), "undo: out of the folder");

            // 堆疊空了：再按一次只說明沒有可以復原的操作
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.Z);
            OperationJourneyTests.AssertToast(session, "沒有可以復原的操作", withUndo: false);

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("operation-keyboard");
            throw;
        }
    }

    /// <summary>
    /// 把受測視窗帶到前景；系統拒絕時不送出任何按鍵，把結果標為無法驗證。這是整個測試唯一一次主動要求前景。
    /// </summary>
    private static void RequireForeground(AppSession session)
    {
        if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
        {
            throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard path was not run.");
        }
    }

    /// <summary>以 F6 在區域之間移動，直到清單擁有焦點。</summary>
    private static void FocusList(AppSession session, Shell shell)
    {
        for (int i = 0; i < 7 && shell.FocusedRegion() != "List"; i++)
        {
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
        }

        Assert.Equal("List", shell.FocusedRegion());
    }

    /// <summary>移動選擇器列出的是資料夾窗格已知的資料夾；等它出現在資料夾窗格。</summary>
    private static void WaitForFolder(AppSession session)
    {
        AutomationElement folders = session.FindElement(ShellIds.FolderPane);
        Assert.True(
            Wait.UntilTrue(() => folders.FindAllDescendants(condition => condition.ByClassName("NavItem")).Any(item => item.Name == Project), Timeout),
            "The folder did not appear in the folder pane.");
    }

    private async Task WaitForServerAsync(ImapTestAccount account, string folder, Func<FolderState, bool> condition, string step)
    {
        (FolderState state, bool satisfied) = await ServerMailbox.WaitForAsync(account, folder, condition, Timeout, _cancellationToken);
        Assert.True(satisfied, $"The server did not reach the expected state ({step}) in {folder}: {ServerMailbox.Describe(state)}");
    }
}
