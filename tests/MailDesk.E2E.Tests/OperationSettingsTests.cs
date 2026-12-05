using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 郵件操作中需要使用者決定的部分，對真實的 IMAP 伺服器（Dovecot）：垃圾桶中的刪除先以確認對話框說明無法復原，
/// 取消時伺服器不變、確認後只清除那一封；設定中自動標已讀的延遲與快速動作的選擇會保存並在下次啟動時沿用。需要 Docker。
/// </summary>
/// <remarks>只使用 UI Automation 的樣式，不送出鍵盤或滑鼠輸入、不把視窗帶到前景；截圖只擷取受測視窗自己的畫面。</remarks>
public sealed class OperationSettingsTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleting_in_the_trash_asks_first_cancel_keeps_the_mail_and_confirming_expunges_only_that_message()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("Trash", OperationJourneyTests.Messages("trash", "回收", account, 2), _cancellationToken);
        }

        string first = OperationJourneyTests.Subject("回收", 1);
        string second = OperationJourneyTests.Subject("回收", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "回收", imap.Port, smtp);
            NavigateToLabel(session, "垃圾桶");
            OperationJourneyTests.WaitForRows(shell, [first, second]);
            OperationJourneyTests.OpenRow(shell, first);

            // 1. 垃圾桶的檢視中刪除就是永久刪除：先確認，按鈕說明結果，內容說明無法復原
            OperationJourneyTests.InvokeCommand(session, "mail.delete");
            AutomationElement dialog = session.FindElement("Dialog");
            Assert.Equal("永久刪除？", dialog.Name);
            Assert.Equal("永久刪除 1 個討論串", session.FindElement("Dialog.Primary").Name);
            Assert.Contains("無法復原", dialog.Properties.HelpText.ValueOrDefault ?? string.Empty, StringComparison.Ordinal);
            shell.Capture("permanent-delete-confirmation");

            // 2. 取消：對話框關閉，清單與伺服器都不變，沒有任何命令送出
            session.FindElement("Dialog.Cancel").Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("Dialog", TimeSpan.FromMilliseconds(200)) is null, ServerTimeout), "The confirmation stayed open after cancel.");
            (FolderState kept, bool removed) = await ServerMailbox.WaitForAsync(
                account, "Trash", state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("trash", 1)), TimeSpan.FromSeconds(3), _cancellationToken);
            Assert.False(removed, "Cancelling deleted the message: " + ServerMailbox.Describe(kept));
            Assert.NotNull(OperationJourneyTests.RowNamed(shell, first));
            Assert.DoesNotContain(imap.Transcript.ClientCommands(), command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));

            // 3. 確認：只清除這一封，通知不帶復原
            OperationJourneyTests.InvokeCommand(session, "mail.delete");
            session.FindElement("Dialog.Primary").Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "已永久刪除 1 個討論串", withUndo: false);
            (FolderState after, bool expunged) = await ServerMailbox.WaitForAsync(
                account, "Trash", state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("trash", 1)), ServerTimeout, _cancellationToken);
            Assert.True(expunged, "The message was not expunged: " + ServerMailbox.Describe(after));
            Assert.True(ServerMailbox.Contains(after, OperationJourneyTests.Id("trash", 2)), "The other message was expunged too: " + ServerMailbox.Describe(after));
            Assert.True(Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, first) is null, ServerTimeout), "The deleted conversation stayed in the list.");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("permanent-delete");
            throw;
        }

        string[] commands = [.. imap.Transcript.ClientCommands()];
        Assert.Contains(commands, command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(commands, command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_auto_mark_read_and_quick_action_settings_take_effect_and_are_kept_for_the_next_launch()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("pref", "偏好", account, 2), _cancellationToken);
        }

        string first = OperationJourneyTests.Subject("偏好", 1);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "偏好", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [first]);

            // 1. 自動標已讀改為手動、第一個快速動作改為標為垃圾郵件
            shell.OpenSettingsFlyout();
            Choose(session.FindElement("MailDesk.Settings.AutoMarkRead"), "手動");
            ChooseQuickAction(session, slot: 1, "標為垃圾郵件");
            shell.Capture("operation-settings", ShellIds.Settings, reopen: shell.OpenSettingsFlyout);
            shell.CloseSettingsFlyout();

            // 2. 手動時開啟郵件不會標為已讀
            OperationJourneyTests.OpenRow(shell, first);
            (FolderState state, bool marked) = await ServerMailbox.WaitForAsync(
                account, "INBOX", s => ServerMailbox.IsSeen(s, OperationJourneyTests.Id("pref", 1)), TimeSpan.FromSeconds(3), _cancellationToken);
            Assert.False(marked, "The conversation was marked read although marking is manual: " + ServerMailbox.Describe(state));

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("operation-settings");
            throw;
        }

        // 3. 設定檔保存了兩個選擇，下次啟動時設定中心顯示同樣的值
        Assert.Equal("Manual", ProfileSettings.Read(session.ProfileDirectory, ProfileSettings.ReadingSection)?["autoMarkRead"]?.GetValue<string>());
        Assert.Contains("MarkJunk", ProfileSettings.Read(session.ProfileDirectory, "quickActions")?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);

        using AppSession relaunched = session.Relaunch(OperationJourneyTests.Options());
        var again = new Shell(relaunched);
        try
        {
            again.OpenSettingsFlyout();
            Assert.Equal("手動", SelectedName(relaunched.FindElement("MailDesk.Settings.AutoMarkRead")));
            Assert.Equal("標為垃圾郵件", relaunched.FindElement("MailDesk.Settings.QuickAction1").Patterns.Selection.Pattern.Selection.Value.Single().Name);
            again.CloseSettingsFlyout();
            Assert.Equal(0, relaunched.Close());
        }
        catch
        {
            relaunched.TryCaptureDiagnosticScreenshot("operation-settings-relaunch");
            throw;
        }
    }

    /// <summary>叫用資料夾窗格中標籤是 <paramref name="label"/> 的項目；有未讀時輔助名稱在標籤之後加上數量。</summary>
    private static void NavigateToLabel(AppSession session, string label)
    {
        AutomationElement folders = session.FindElement(ShellIds.FolderPane);
        AutomationElement item = Wait.Until(
            () => folders.FindAllDescendants(condition => condition.ByClassName("NavItem"))
                .FirstOrDefault(element => element.Name == label || element.Name.StartsWith(label + "，", StringComparison.Ordinal) || element.Name.StartsWith(label + " ", StringComparison.Ordinal)),
            ServerTimeout) ?? throw new InvalidOperationException($"The folder pane has no item labelled '{label}'.");
        item.Patterns.Invoke.Pattern.Invoke();
        Assert.True(
            Wait.UntilTrue(() => session.FindElement(ShellIds.ListTitle).Name.Contains(label, StringComparison.Ordinal), ServerTimeout),
            $"The list did not switch to '{label}'.");
    }

    /// <summary>以輔助技術的選取選擇分段控制項中名稱相同的項目。</summary>
    private static void Choose(AutomationElement segmented, string name)
    {
        AutomationElement item = Wait.Until(
            () => segmented.FindAllChildren().FirstOrDefault(child => child.Name == name),
            ServerTimeout) ?? throw new InvalidOperationException($"No '{name}' in '{segmented.Properties.AutomationId.ValueOrDefault}'.");
        item.Patterns.SelectionItem.Pattern.Select();
        Assert.True(Wait.UntilTrue(() => SelectedName(segmented) == name, ServerTimeout), $"'{name}' was not selected.");
    }

    private static string? SelectedName(AutomationElement selector) =>
        selector.Patterns.Selection.Pattern.Selection.Value.FirstOrDefault()?.Name;

    /// <summary>展開第 <paramref name="slot"/> 個快速動作的下拉選單，以輔助技術選取名稱相同的項目再收合。</summary>
    private static void ChooseQuickAction(AppSession session, int slot, string name)
    {
        AutomationElement box = session.FindElement("MailDesk.Settings.QuickAction" + slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
        box.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement item = Wait.Until(
            () => box.FindAllDescendants().FirstOrDefault(child => child.Name == name && child.Patterns.SelectionItem.IsSupported),
            ServerTimeout) ?? throw new InvalidOperationException($"No quick action named '{name}'.");
        item.Patterns.SelectionItem.Pattern.Select();
        box.Patterns.ExpandCollapse.Pattern.Collapse();
        Assert.True(Wait.UntilTrue(() => SelectedName(box) == name, ServerTimeout), $"Quick action {slot} is not '{name}'.");
    }
}
