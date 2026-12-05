using System.Text;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests.Sending;

/// <summary>
/// 寄送的旅程，對真實的 IMAP 伺服器（Dovecot）與行程內的 SMTP 伺服器：內嵌的回覆經 SMTP 寄出並在收件端（SMTP 伺服器）收到，
/// 倒數期間取消回到草稿而沒有寄出，以及延後寄送成為排程中的寄送。需要 Docker。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的樣式（叫用、設定數值），不送出鍵盤或滑鼠輸入。送出前倒數以設定檔的 <c>sending.undoSeconds</c> 控制。
/// SMTP 伺服器只保存收到的郵件、不轉交到 IMAP 的收件匣，所以「收件端收到」以 SMTP 伺服器收到的信封與內容判斷。
/// </remarks>
public sealed class SendJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string InlineComposeId = "MailDesk.Compose";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task S01_a_reply_is_sent_through_the_test_server_and_received_there()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("s01", "寄出回覆");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options(undoSeconds: 0));
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "寄送", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [subject]);
            OperationJourneyTests.OpenRow(shell, subject);

            // 1. 內嵌回覆：收件者已帶入，直接寄送（倒數設為 0 秒）
            OpenInlineReply(session);
            session.FindElement("compose.send").Patterns.Invoke.Pattern.Invoke();

            // 2. 撰寫區收起，SMTP 伺服器收到郵件：信封的收件者是原寄件者，內容是這封回覆
            WaitForInlineComposeToClose(session);
            ReceivedSmtpMessage received = await smtp.MessageReceived.WaitAsync(Timeout, _cancellationToken);
            Assert.Equal(account.UserName, received.EnvelopeFrom, ignoreCase: true);
            Assert.Equal(["colleague1@example.org"], received.EnvelopeRecipients);
            string content = Encoding.UTF8.GetString(received.Data.Span);
            Assert.Contains("In-Reply-To: <" + OperationJourneyTests.Id("s01", 1) + ">", content, StringComparison.Ordinal);
            Assert.DoesNotContain("Bcc:", content, StringComparison.OrdinalIgnoreCase);

            // 3. 伺服器接受之後回報已寄出
            Assert.True(Wait.UntilTrue(() => OperationJourneyTests.ToastText(session) == "已寄出", Timeout), "The sent notice did not appear: " + OperationJourneyTests.ToastText(session));
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("s01");
            throw;
        }
    }

    [Fact]
    public async Task S02_cancel_during_the_countdown_returns_to_the_draft_and_nothing_is_sent()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("s02", "取消寄送");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options(undoSeconds: 30));
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "取消", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [subject]);
            OperationJourneyTests.OpenRow(shell, subject);

            // 1. 寄送：撰寫區收起，出現 30 秒的倒數通知（收件者摘要是原寄件者的名稱）
            OpenInlineReply(session);
            session.FindElement("compose.send").Patterns.Invoke.Pattern.Invoke();
            WaitForInlineComposeToClose(session);
            AutomationElement cancel = session.FindElement("Toast.Cancel", Timeout);
            Assert.Contains("同事1", OperationJourneyTests.ToastText(session) ?? string.Empty, StringComparison.Ordinal);
            shell.Capture("s02-countdown", ShellIds.Toast);

            // 2. 取消：返回草稿，撰寫區以同一份草稿重新開啟
            cancel.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(InlineComposeId, TimeSpan.FromMilliseconds(300)) is not null, Timeout),
                "The draft did not reopen after cancelling.");
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.ToastText(session) == "已取消寄送，草稿已重新開啟", Timeout),
                "The cancelled notice did not appear: " + OperationJourneyTests.ToastText(session));

            // 3. 原本的倒數早已過了也沒有寄出
            await Task.Delay(TimeSpan.FromSeconds(3), _cancellationToken);
            Assert.Empty(smtp.Messages);
            Assert.Equal(0L, Scalar(session.ProfileDirectory, "SELECT count(*) FROM submission"));
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("s02");
            throw;
        }
    }

    [Fact]
    public async Task S03_send_later_schedules_the_reply_for_the_chosen_time_without_sending_it()
    {
        (ImapTestAccount account, string subject) = await SeedAsync("s03", "延後寄送");
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options(undoSeconds: 5));
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "延後", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [subject]);
            OperationJourneyTests.OpenRow(shell, subject);

            // 1. 寄送選單的延後寄送開啟選擇器
            OpenInlineReply(session);
            session.FindElement("MailDesk.Compose.SendOptions").Patterns.Invoke.Pattern.Invoke();
            session.FindElement("compose.sendLater", Timeout).Patterns.Invoke.Pattern.Invoke();
            AutomationElement picker = session.FindElement("MailDesk.SendLater", Timeout);
            shell.Capture("s03-send-later", "MailDesk.SendLater");

            // 2. 選「明天上午」：撰寫區收起，說明預定的時間
            AutomationElement tomorrow = picker.FindFirstDescendant(condition => condition.ByAutomationId("MailDesk.SendLater.TomorrowMorning"))
                ?? throw new InvalidOperationException("The tomorrow morning option is missing.");
            tomorrow.Patterns.Invoke.Pattern.Invoke();
            WaitForInlineComposeToClose(session);
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.ToastText(session)?.StartsWith("將於 ", StringComparison.Ordinal) == true, Timeout),
                "The scheduled notice did not appear: " + OperationJourneyTests.ToastText(session));

            // 3. 寄送是排程中的延後寄送（待寄匣讀取同一筆寄送），倒數的時間過了也沒有寄出
            await Task.Delay(TimeSpan.FromSeconds(7), _cancellationToken);
            Assert.Empty(smtp.Messages);
            Assert.Equal(1L, Scalar(session.ProfileDirectory, "SELECT count(*) FROM submission WHERE state = 'scheduled' AND is_delayed = 1"));
            long dueAt = Scalar(session.ProfileDirectory, "SELECT due_at FROM schedule WHERE kind = 'send' AND state = 'pending'");
            DateTimeOffset tomorrowMorning = new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(8)).ToUniversalTime();
            Assert.Equal(tomorrowMorning.ToUnixTimeMilliseconds(), dueAt);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("s03");
            throw;
        }
    }

    private static AppLaunchOptions Options(int undoSeconds) => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).With("sending", new { undoSeconds }).Prepare,
    };

    private static void OpenInlineReply(AppSession session)
    {
        OperationJourneyTests.InvokeCommand(session, "mail.reply");
        Assert.True(
            Wait.UntilTrue(() => session.MainWindow.FindFirstDescendant(condition => condition.ByAutomationId(InlineComposeId)) is not null, Timeout),
            "The reply did not open inline below the thread.");
        AutomationElement local = session.FindElement("MailDesk.Compose.Status.Local");
        Assert.True(Wait.UntilTrue(() => local.Name.Length > 0, Timeout), "The reply has no save status.");
    }

    private static void WaitForInlineComposeToClose(AppSession session) =>
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(InlineComposeId, TimeSpan.FromMilliseconds(300)) is null, Timeout),
            "The inline compose did not close after sending.");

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
