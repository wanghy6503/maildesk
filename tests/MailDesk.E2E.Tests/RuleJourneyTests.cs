using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 來信規則，對真實的 IMAP 伺服器（Dovecot）：在規則視窗以預設的條件與動作建立「寄件者包含 X → 標為已讀」，模擬執行只列出會符合的討論串、
/// 不改變伺服器；之後伺服器送來一封符合的新郵件，同步後它在伺服器上被標為已讀，已經在信箱中的郵件不受影響。需要 Docker。
/// </summary>
/// <remarks>
/// 下拉選單的彈出清單在視窗不是作用中時會立即收起，測試不搶前景就無法可靠地改變動作的種類，
/// 所以使用預設的動作；其他動作與它們的伺服器結果由規則引擎的整合測試涵蓋。
/// </remarks>
public sealed class RuleJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string RuleName = "電子報標為已讀";
    private const string Newsletter = "news@example.org";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rule_built_in_the_rules_window_applies_to_newly_arriving_mail_and_its_simulation_changes_nothing()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", [Message(account, "rule-old", "電子報 第 1 期", DateTimeOffset.Now.AddHours(-3))], _cancellationToken);
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("rule", "工作", account, 1), _cancellationToken);
        }

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "規則", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, ["電子報 第 1 期", OperationJourneyTests.Subject("工作", 1)]);

            // 從設定中心的「規則」開啟規則視窗：說明規則只存在這台電腦
            shell.OpenSettingsCenter();
            shell.ShowSettingsCategory("Rules");
            session.FindElement("MailDesk.Settings.ManageRules").Patterns.Invoke.Pattern.Invoke();
            AutomationElement window = session.FindElement("MailDesk.Rules", Timeout);

            // 設定中心是另一個視窗，規則視窗開啟之後就不再需要它
            shell.CloseSettingsCenter();
            Assert.NotNull(session.TryFindElement("MailDesk.Rules.LocalOnly", Timeout));

            // 新規則：預設一個「寄件者包含」條件與一個「標為已讀」動作，填入名稱與寄件者就能儲存
            session.FindElement("MailDesk.Rules.New").Patterns.Invoke.Pattern.Invoke();
            session.FindElement("MailDesk.Rules.Editor.Name", Timeout).Patterns.Value.Pattern.SetValue(RuleName);
            session.FindElement("MailDesk.Rules.Condition.Value").Patterns.Value.Pattern.SetValue(Newsletter);
            session.FindElement("MailDesk.Rules.Editor.Save").Patterns.Invoke.Pattern.Invoke();
            AutomationElement list = session.FindElement("MailDesk.Rules.List");
            Assert.True(
                Wait.UntilTrue(() => list.FindAllDescendants(condition => condition.ByControlType(ControlType.ListItem)).Any(row => row.Name.Contains(RuleName, StringComparison.Ordinal)), Timeout),
                "The saved rule did not appear in the list. Cannot save: " + session.FindElement("MailDesk.Rules.Editor.CannotSave").Name);

            // 模擬執行（預設是收件匣）：已經在信箱中的那一期會符合，但不寫入、不送出伺服器命令
            session.FindElement("MailDesk.Rules.Simulation.Run").Patterns.Invoke.Pattern.Invoke();
            AutomationElement result = session.FindElement("MailDesk.Rules.Simulation.Result");
            Assert.True(
                Wait.UntilTrue(() => result.Name.Contains("有 1 個討論串會符合", StringComparison.Ordinal), Timeout),
                $"The simulation reported '{result.Name}'.");
            shell.Capture("rules-window", "MailDesk.Rules");
            FolderState afterSimulation = await ServerMailbox.ReadAsync(account, "INBOX", _cancellationToken);
            Assert.False(ServerMailbox.IsSeen(afterSimulation, "rule-old@example.com"), "The simulation changed the server: " + ServerMailbox.Describe(afterSimulation));

            // 標題列的關閉按鈕沒有輔助名稱，以識別碼尋找
            AutomationElement closeButton = window.FindFirstDescendant(condition => condition.ByAutomationId("TitleBarCloseButton"))
                ?? throw new InvalidOperationException("The rules window has no close button.");
            closeButton.Patterns.Invoke.Pattern.Invoke();
            if (!Wait.UntilTrue(() => session.TryFindElement("MailDesk.Rules", TimeSpan.FromMilliseconds(200)) is null, Timeout))
            {
                shell.Capture("rules-window-not-closed", "MailDesk.Rules");
                Assert.Fail("The rules window stayed open after its close button was invoked.");
            }

            // 伺服器送來一封符合的新郵件：同步後在伺服器上被標為已讀
            await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
            {
                await seeder.AppendAsync("INBOX", [Message(account, "rule-new", "電子報 第 2 期", DateTimeOffset.Now)], _cancellationToken);
            }

            (FolderState inbox, bool applied) = await ServerMailbox.WaitForAsync(
                account, "INBOX", state => ServerMailbox.IsSeen(state, "rule-new@example.com"), SyncTimeout, _cancellationToken);
            Assert.True(applied, "The rule did not mark the new newsletter read on the server: " + ServerMailbox.Describe(inbox));

            // 規則只套用於新到達的郵件：已經在信箱中的那一期與不符合的郵件都不受影響
            Assert.False(ServerMailbox.IsSeen(inbox, "rule-old@example.com"), "The rule touched mail that was already in the mailbox: " + ServerMailbox.Describe(inbox));
            Assert.False(ServerMailbox.IsSeen(inbox, OperationJourneyTests.Id("rule", 1)), "The rule touched mail from another sender: " + ServerMailbox.Describe(inbox));
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("rule-journey");
            throw;
        }
    }

    private static TestMessage Message(ImapTestAccount account, string id, string subject, DateTimeOffset date) =>
        new TestMessageBuilder(id.Length)
            .WithSubject(subject)
            .WithFrom("電子報", Newsletter)
            .WithTo("收件者", account.UserName)
            .WithMessageId(id + "@example.com")
            .WithTextBody("本期內容")
            .WithDate(date)
            .Build();
}
