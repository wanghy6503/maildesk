using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Attention;

/// <summary>
/// 需要處理中心的旅程，對真實的 IMAP 伺服器（Dovecot）與行程內的 SMTP 伺服器：SMTP 伺服器收完郵件內容卻不送最後的回覆就斷線，
/// 寄送成為結果待確認；標題列出現數量，按下開啟中心，中心列出這封郵件，按它的主要動作開啟待寄匣並選取那一列。需要 Docker。
/// </summary>
/// <remarks>只使用 UI Automation 的樣式（叫用、選取），不送出鍵盤或滑鼠輸入。送出前倒數設為 0 秒。</remarks>
public sealed class AttentionCenterJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string InlineComposeId = "MailDesk.Compose";
    private const string OutcomeUnknown = "不確定是否已寄出";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task N01_an_outcome_unknown_message_is_listed_in_the_center_and_its_action_selects_it_in_the_outbox()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("n01", "需要處理中心");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.DropAt(SmtpStage.EndOfData);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "中心", dovecot.Server.Port, smtp);
            await SendReplyAsync(session, shell, subject, smtp);

            // 1. 標題列出現需要處理的數量
            AutomationElement badge = Wait.Until(
                () => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(300)) is { IsOffscreen: false } found ? found : null,
                Timeout) ?? throw new InvalidOperationException("The attention count did not appear.");

            // 2. 按下數量開啟中心；清單的每一列有可讀的名稱（標題、說明與時間），不是資料物件的型別
            badge.Patterns.Invoke.Pattern.Invoke();
            AutomationElement list = session.FindElement("MailDesk.AttentionCenter.List", Timeout);
            AutomationElement row = Wait.Until(
                () => list.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.AttentionCenter.Row"))
                    .FirstOrDefault(candidate => candidate.Name.Contains(OutcomeUnknown, StringComparison.Ordinal)),
                Timeout) ?? throw new InvalidOperationException("No row in the center says: " + OutcomeUnknown);
            Assert.Contains(subject, row.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("ViewModel", row.Name, StringComparison.Ordinal);
            shell.Capture("n01-attention-center", "MailDesk.AttentionCenter");

            // 3. 主要動作（以叫用執行）：中心關閉，待寄匣開啟並選取那一列
            AutomationElement action = row.FindFirstDescendant(condition => condition.ByAutomationId("MailDesk.AttentionCenter.Action"))
                ?? throw new InvalidOperationException("The row has no primary action.");
            Assert.StartsWith("開啟待寄匣：", action.Name, StringComparison.Ordinal);
            Assert.Contains(subject, action.Name, StringComparison.Ordinal);
            action.Patterns.Invoke.Pattern.Invoke();

            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.AttentionCenter.List", TimeSpan.FromMilliseconds(300)) is null, Timeout),
                "The center did not close.");
            AutomationElement outbox = session.FindElement("MailDesk.Outbox.List", Timeout);
            Assert.True(
                Wait.UntilTrue(
                    () => outbox.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.Outbox.Row"))
                        .Any(candidate => candidate.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault && candidate.Name.Contains(OutcomeUnknown, StringComparison.Ordinal)),
                    Timeout),
                "The outbox row is not selected.");
            Assert.Equal(OutcomeUnknown, session.FindElement("MailDesk.Outbox.Submission.State", Timeout).Name);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("n01");
            throw;
        }
    }

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).With("sending", new { undoSeconds = 0 }).Prepare,
    };

    /// <summary>開啟郵件、內嵌回覆並寄出，等到 SMTP 伺服器收完內容後斷線。</summary>
    private async Task SendReplyAsync(AppSession session, Shell shell, string subject, ScriptedSmtpServer smtp)
    {
        OperationJourneyTests.WaitForRows(shell, [subject]);
        OperationJourneyTests.OpenRow(shell, subject);
        OperationJourneyTests.InvokeCommand(session, "mail.reply");
        Assert.True(
            Wait.UntilTrue(() => session.MainWindow.FindFirstDescendant(condition => condition.ByAutomationId(InlineComposeId)) is not null, Timeout),
            "The reply did not open inline below the thread.");
        AutomationElement local = session.FindElement("MailDesk.Compose.Status.Local");
        Assert.True(Wait.UntilTrue(() => local.Name.Length > 0, Timeout), "The reply has no save status.");
        session.FindElement("compose.send").Patterns.Invoke.Pattern.Invoke();
        Assert.Equal(SmtpStage.EndOfData, await smtp.ConnectionDropped.WaitAsync(Timeout, _cancellationToken));
    }

    private async Task<(ImapTestAccount Account, string Subject)> SeedAsync(string prefix, string stem)
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages(prefix, stem, account, 1), _cancellationToken);
        }

        return (account, OperationJourneyTests.Subject(stem, 1));
    }
}
