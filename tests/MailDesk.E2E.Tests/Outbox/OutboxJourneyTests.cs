using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests.Outbox;

/// <summary>
/// 待寄匣的旅程，對真實的 IMAP 伺服器（Dovecot）與行程內的 SMTP 伺服器：SMTP 伺服器收完郵件內容卻不送最後的回覆就斷線，
/// 寄送因此成為結果待確認；在待寄匣核對寄件備份（找不到）、確認已寄出，或在確認對話框之後重新寄送。需要 Docker。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的樣式（叫用、選取），不送出鍵盤或滑鼠輸入。SMTP 伺服器不把郵件放進 IMAP 的寄件備份，
/// 所以核對一定找不到；送出前倒數設為 0 秒。
/// </remarks>
public sealed class OutboxJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string InlineComposeId = "MailDesk.Compose";
    private const string OutboxItemId = "MailDesk.FolderPane.Outbox";
    private const string OutcomeUnknown = "不確定是否已寄出";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task O01_an_outcome_unknown_message_is_checked_against_the_sent_folder_and_then_confirmed_as_sent()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("o01", "結果待確認");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.DropAt(SmtpStage.EndOfData);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "待寄", dovecot.Server.Port, smtp);

            // 1. 寄出回覆：伺服器收完內容就斷線，寄送成為結果待確認，標題列出現需要處理
            await SendReplyAsync(session, shell, subject, smtp);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(300))?.IsOffscreen == false, Timeout),
                "The attention count did not appear.");

            // 2. 資料夾窗格最上方的待寄匣（徽章是需要處理的數量）開啟待寄匣，選取那一列
            OpenOutboxRow(session, OutcomeUnknown);
            shell.Capture("o01-outcome-unknown", "MailDesk.Outbox");
            Assert.Equal(OutcomeUnknown, session.FindElement("MailDesk.Outbox.Submission.State").Name);
            Assert.Equal(
                ["MailDesk.Outbox.Action.Reconcile", "MailDesk.Outbox.Action.ConfirmSent", "MailDesk.Outbox.Action.Resend", "MailDesk.Outbox.Action.ReturnToDraft"],
                ActionIds(session));

            // 3. 核對：寄件備份中找不到，寄送維持結果待確認並說明伺服器仍可能已經寄出
            Invoke(session, "MailDesk.Outbox.Action.Reconcile");
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.ToastText(session) == "帳號連線時會核對寄件備份", Timeout),
                "The reconcile notice did not appear: " + OperationJourneyTests.ToastText(session));
            Assert.True(
                Wait.UntilTrue(() => SubmissionLines(session).Any(line => line.StartsWith("寄件備份中找不到這封郵件", StringComparison.Ordinal)), Timeout),
                "The not-found explanation did not appear: " + string.Join(" | ", SubmissionLines(session)));
            Assert.Equal(OutcomeUnknown, session.FindElement("MailDesk.Outbox.Submission.State").Name);
            Assert.Single(smtp.Messages);

            // 4. 確認已寄出：成為已接受（完成組），需要處理消失，沒有再次提交
            Invoke(session, "MailDesk.Outbox.Action.ConfirmSent");
            Assert.True(
                Wait.UntilTrue(() => session.FindElement("MailDesk.Outbox.Submission.State").Name.StartsWith("已寄出", StringComparison.Ordinal), Timeout),
                "The message did not become sent.");
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(300)) is not { IsOffscreen: false }, Timeout),
                "The attention count did not go away.");
            Assert.Equal(1L, Scalar(session.ProfileDirectory, "SELECT count(*) FROM submission WHERE state = 'accepted'"));
            Assert.Single(smtp.Messages);
            Assert.Empty(ActionIds(session));
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("o01");
            throw;
        }
    }

    [Fact]
    public async Task O02_sending_an_outcome_unknown_message_again_warns_first_and_reuses_the_same_message_id()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("o02", "重新寄送");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.DropAt(SmtpStage.EndOfData);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "重寄", dovecot.Server.Port, smtp);
            await SendReplyAsync(session, shell, subject, smtp);
            OpenOutboxRow(session, OutcomeUnknown);

            // 1. 重新寄送先以對話框說明收件者可能收到兩封，預設按鈕是取消；取消時沒有再次提交
            Invoke(session, "MailDesk.Outbox.Action.Resend");
            Assert.Equal("重新寄送", session.FindElement("Dialog.Primary", Timeout).Name);
            // 對話框的說明文字是它的輔助說明（HelpText），不是另一個子元素
            Assert.Contains("兩封", session.FindElement("Dialog").Properties.HelpText.ValueOrDefault ?? string.Empty, StringComparison.Ordinal);
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault == "Dialog.Cancel", Timeout),
                "The safe choice is not the default.");
            shell.Capture("o02-resend-confirmation", "Dialog");
            session.FindElement("Dialog.Cancel").Patterns.Invoke.Pattern.Invoke();
            await Task.Delay(TimeSpan.FromSeconds(2), _cancellationToken);
            Assert.Single(smtp.Messages);

            // 2. 確認之後以同一份快照、同一個 Message-ID 再提交一次（伺服器再次斷線，又是結果待確認）
            Invoke(session, "MailDesk.Outbox.Action.Resend");
            session.FindElement("Dialog.Primary", Timeout).Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => smtp.Messages.Count == 2, Timeout),
                "The message was not submitted again.");
            Assert.Equal(MessageId(smtp.Messages[0]), MessageId(smtp.Messages[1]));
            Assert.True(
                Wait.UntilTrue(() => session.FindElement("MailDesk.Outbox.Submission.State").Name == OutcomeUnknown, Timeout),
                "The resent message did not become outcome unknown again.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("o02");
            throw;
        }
    }

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).With("sending", new { undoSeconds = 0 }).Prepare,
    };

    private static string? MessageId(ReceivedSmtpMessage message) =>
        Encoding.UTF8.GetString(message.Data.Span)
            .Split("\r\n")
            .FirstOrDefault(line => line.StartsWith("Message-ID:", StringComparison.OrdinalIgnoreCase));

    private static void Invoke(AppSession session, string automationId) =>
        session.FindElement(automationId, Timeout).Patterns.Invoke.Pattern.Invoke();

    /// <summary>開啟待寄匣並選取狀態文字相符的那一列。</summary>
    private static void OpenOutboxRow(AppSession session, string status)
    {
        AutomationElement item = Wait.Until(
            () => session.TryFindElement(OutboxItemId, TimeSpan.FromMilliseconds(300)) is { IsOffscreen: false } found ? found : null,
            Timeout) ?? throw new InvalidOperationException("The outbox item did not appear in the folder pane.");
        item.Patterns.Invoke.Pattern.Invoke();
        AutomationElement list = session.FindElement("MailDesk.Outbox.List", Timeout);
        AutomationElement row = Wait.Until(
            () => list.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.Outbox.Row"))
                .FirstOrDefault(candidate => candidate.Name.Contains(status, StringComparison.Ordinal)),
            Timeout) ?? throw new InvalidOperationException("No outbox row says: " + status);
        row.Patterns.SelectionItem.Pattern.Select();
        Assert.True(Wait.UntilTrue(() => session.TryFindElement("MailDesk.Outbox.Detail", TimeSpan.FromMilliseconds(300)) is not null, Timeout), "The detail did not appear.");
    }

    private static string[] ActionIds(AppSession session) =>
        [.. session.FindElement("MailDesk.Outbox.Actions").FindAllDescendants(condition => condition.ByControlType(ControlType.Button))
            .Select(button => button.Properties.AutomationId.ValueOrDefault ?? string.Empty)];

    private static string[] SubmissionLines(AppSession session) =>
        session.FindElement("MailDesk.Outbox.Submission.Lines").Name.Split(Environment.NewLine);

    /// <summary>以唯讀的方式查詢設定檔中的郵件資料庫。</summary>
    private static long Scalar(string profileDirectory, string sql)
    {
        long value;
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(profileDirectory, "mail.db")};Mode=ReadOnly"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            value = Convert.ToInt64(command.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
        }

        SqliteConnection.ClearAllPools();
        return value;
    }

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
        Assert.True(
            Wait.UntilTrue(() => OperationJourneyTests.ToastText(session) == OutcomeUnknown, Timeout),
            "The outcome unknown notice did not appear: " + OperationJourneyTests.ToastText(session));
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
