using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.Integration.Tests.Sending.Transport;

/// <summary>
/// SMTP 提交的結果分類與寄送的最終狀態，對行程內可編寫行為的 SMTP 伺服器與故障注入代理：連線被拒、歡迎訊息、驗證、
/// 各階段的拒絕、部分收件者被拒（沒有送 DATA、伺服器沒有郵件）、斷線與逾時。內容開始傳送之後的失敗是結果待確認，
/// 寄送工作者不再提交它；線路上的位元組等於快照，EHLO 不含電腦名稱。
/// </summary>
public sealed class SmtpSubmissionTests
{
    private const string UserName = SmtpSendingHarness.Sender;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_accepted_submission_puts_exactly_the_snapshot_on_the_wire_with_the_loopback_ehlo_name()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync(attachmentSize: 5000);

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(proxy));

        Assert.Equal(new SubmissionAccepted("2.0.0 Ok: queued as MD000001"), result);
        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Equal("2.0.0 Ok: queued as MD000001", entry.ServerResponse);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(frozen.Snapshot, received.Data.ToArray());
        Assert.Equal(SmtpSendingHarness.Sender, received.EnvelopeFrom);
        Assert.Equal(SmtpSendingHarness.Recipients, received.EnvelopeRecipients);
        string wire = Encoding.ASCII.GetString(received.Data.Span);
        Assert.DoesNotContain("\r\nBcc:", wire, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, wire, StringComparison.OrdinalIgnoreCase);

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Equal(
            [
                "EHLO [127.0.0.1]",
                "AUTH PLAIN ***",
                $"MAIL FROM:<{SmtpSendingHarness.Sender}> SIZE={frozen.Snapshot.Length}",
                .. SmtpSendingHarness.Recipients.Select(recipient => $"RCPT TO:<{recipient}>"),
                "DATA",
                ".",
                "QUIT",
            ],
            commands);
        Assert.DoesNotContain(commands, command => command.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_refused_connection_is_temporary_and_the_submission_waits_for_a_retry()
    {
        int closedPort = ClosedPort();
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, ProtocolTestSupport.SmtpPasswordSettings(IPAddress.Loopback.ToString(), closedPort, UserName));

        var retryable = Assert.IsType<SubmissionRetryableFailure>(result);
        Assert.Equal(nameof(MailErrorReason.Unreachable), retryable.Error.Reason);
        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal(1, entry.Attempts);
        Assert.NotNull(entry.NextAttemptAt);
    }

    [Theory]
    [InlineData("greeting 421", nameof(SubmissionRetryableFailure), SubmissionState.Queued, null, "421 4.3.2")]
    [InlineData("greeting 554", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.ServerRejected, "554 5.7.1")]
    [InlineData("ehlo 550", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.ServerRejected, "550 5.7.1")]
    [InlineData("auth 535", nameof(SubmissionAuthenticationFailure), SubmissionState.Queued, null, "535 5.7.8")]
    [InlineData("auth 535 5.7.139", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.AuthenticationMethodDisabled, "535 5.7.139")]
    [InlineData("mail from 451", nameof(SubmissionRetryableFailure), SubmissionState.Queued, null, "451 4.3.0")]
    [InlineData("mail from 550", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.SenderRejected, "550 5.7.1")]
    [InlineData("mail from 552", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.MessageTooLarge, "552 5.3.4")]
    [InlineData("rcpt to 450", nameof(SubmissionRetryableFailure), SubmissionState.Queued, null, "450 4.2.1")]
    [InlineData("data 451", nameof(SubmissionRetryableFailure), SubmissionState.Queued, null, "451 4.3.0")]
    [InlineData("data 554", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.ServerRejected, "554 5.5.1")]
    [InlineData("after content 452", nameof(SubmissionRetryableFailure), SubmissionState.Queued, null, "452 4.3.1")]
    [InlineData("after content 554", nameof(SubmissionPermanentFailure), SubmissionState.NeedsAttention, SubmissionAttentionReason.ServerRejected, "554 5.7.1")]
    public async Task A_server_rejection_is_classified_by_its_stage_and_status_and_the_submission_follows(
        string situation,
        string outcome,
        SubmissionState state,
        SubmissionAttentionReason? reason,
        string code)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        Reject(server, situation);
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(proxy));

        Assert.Equal(outcome, result.GetType().Name);
        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(state, entry.State);
        Assert.Equal(reason, entry.AttentionReason);
        Assert.Equal(code, entry.LastError?.Code);

        // 驗證被拒與永久失敗不計入暫時性的嘗試；暫時性的失敗計一次
        Assert.Equal(outcome == nameof(SubmissionRetryableFailure) ? 1 : 0, entry.Attempts);
        Assert.All(server.Messages, message => Assert.NotEqual(SmtpMessageOutcome.Accepted, message.Outcome));
    }

    [Fact]
    public async Task A_partly_rejected_recipient_list_aborts_before_data_lists_each_rejection_and_the_server_has_no_mail()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectRecipient(SmtpSendingHarness.Recipients[1], 550, $"5.1.1 <{SmtpSendingHarness.Recipients[1]}>: Recipient address rejected");
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(proxy));

        var permanent = Assert.IsType<SubmissionPermanentFailure>(result);
        Assert.Equal(SubmissionAttentionReason.RecipientsRejected, permanent.Reason);
        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(
            [new RejectedRecipient(SmtpSendingHarness.Recipients[1], "550 5.1.1", "5.1.1 <<address>>: Recipient address rejected")],
            entry.RejectedRecipients);
        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.DoesNotContain("DATA", commands);
        Assert.Contains("RSET", commands);
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task A_snapshot_larger_than_the_advertised_size_is_too_large_without_any_mail_command()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { MaxSize = 1000 });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync(attachmentSize: 5000);

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(proxy));

        Assert.Equal(SubmissionAttentionReason.MessageTooLarge, Assert.IsType<SubmissionPermanentFailure>(result).Reason);
        Assert.Equal(SubmissionState.NeedsAttention, (await harness.EntryAsync(frozen.Submission)).State);
        Assert.Equal(["EHLO [127.0.0.1]", "AUTH PLAIN ***", "QUIT"], proxy.Transcript.ClientCommands());
    }

    [Fact]
    public async Task A_drop_before_the_data_reply_is_certainly_not_sent_and_temporary()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(SmtpStage.Data);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(server));

        Assert.IsType<SubmissionRetryableFailure>(result);
        Assert.Equal(SubmissionState.Queued, (await harness.EntryAsync(frozen.Submission)).State);
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task A_drop_in_the_middle_of_the_content_is_unknown_and_the_worker_never_submits_it_again()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropInBody(2000);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync(attachmentSize: 300_000);

        await AssertUnknownAndNeverResentAsync(harness, frozen, Settings(server), () => server.Messages.Count, expectedMessages: 0, attachmentSize: 300_000);
        Assert.Equal([SmtpStage.Body, SmtpStage.Body], server.Drops);
    }

    [Fact]
    public async Task A_drop_after_the_whole_content_before_the_final_reply_is_unknown_and_the_worker_never_submits_it_again()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(SmtpStage.EndOfData);
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        await AssertUnknownAndNeverResentAsync(harness, frozen, Settings(server), () => server.Messages.Count, expectedMessages: 1);
        Assert.All(server.Messages, message => Assert.Equal(SmtpMessageOutcome.Dropped, message.Outcome));
    }

    [Fact]
    public async Task A_lost_final_reply_through_the_proxy_is_unknown_although_the_server_accepted_the_mail()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        ProxyRule lost = proxy.AddRule(new ProxyRule(".", ProxyAction.CutBeforeReply));
        await using var harness = new SmtpSendingHarness();
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(proxy));
        await lost.Fired;

        Assert.IsType<SubmissionOutcomeUnknown>(result);
        Assert.Equal(SubmissionState.OutcomeUnknown, (await harness.EntryAsync(frozen.Submission)).State);
        Assert.Equal(SmtpMessageOutcome.Accepted, Assert.Single(server.Messages).Outcome);
    }

    [Fact]
    public async Task A_timeout_before_the_final_reply_is_unknown_while_the_server_goes_on_to_accept_the_mail()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DelayReply(SmtpStage.EndOfData, TimeSpan.FromSeconds(3));
        await using var harness = new SmtpSendingHarness(new MailConnectionOptions { CommandTimeout = TimeSpan.FromMilliseconds(500) });
        SmtpSendingHarness.Frozen frozen = await harness.FreezeAsync();

        SubmissionResult result = await harness.SubmitOnceAsync(frozen, Settings(server));

        var unknown = Assert.IsType<SubmissionOutcomeUnknown>(result);
        Assert.Equal(nameof(MailErrorReason.TimedOut), unknown.Error.Reason);
        Assert.Equal(SubmissionState.OutcomeUnknown, (await harness.EntryAsync(frozen.Submission)).State);
        Assert.Equal(SmtpMessageOutcome.Accepted, (await server.MessageReceived.WaitAsync(TimeSpan.FromSeconds(30), Token)).Outcome);
    }

    /// <summary>
    /// 寄送工作者提交一次得到結果不明；之後再喚醒它（同一帳號新的寄送進來、遇到同樣的故障）也不會再提交那一筆，伺服器收到的郵件數只因新的寄送增加。
    /// </summary>
    private static async Task AssertUnknownAndNeverResentAsync(
        SmtpSendingHarness harness,
        SmtpSendingHarness.Frozen frozen,
        AccountConnectionSettings settings,
        Func<int> messages,
        int expectedMessages,
        int attachmentSize = 0)
    {
        await harness.StartWorkerAsync(settings);
        await harness.WaitForStateAsync(frozen.Submission, SubmissionState.OutcomeUnknown);
        Assert.Equal(expectedMessages, messages());

        SmtpSendingHarness.Frozen next = await harness.FreezeAsync(attachmentSize, frozen.Account);
        await harness.WaitForStateAsync(next.Submission, SubmissionState.OutcomeUnknown);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Token);

        Assert.Equal(SubmissionState.OutcomeUnknown, (await harness.EntryAsync(frozen.Submission)).State);
        Assert.Equal(expectedMessages * 2, messages());
    }

    private static AccountConnectionSettings Settings(FaultProxy proxy) => ProtocolTestSupport.SmtpPasswordSettings(proxy.Host, proxy.Port, UserName);

    private static AccountConnectionSettings Settings(ScriptedSmtpServer server) => ProtocolTestSupport.SmtpPasswordSettings(server.Host, server.Port, UserName);

    private static void Reject(ScriptedSmtpServer server, string situation)
    {
        switch (situation)
        {
            case "greeting 421":
                server.RejectAt(SmtpStage.Greeting, 421, "4.3.2 Service not available");
                break;
            case "greeting 554":
                server.RejectAt(SmtpStage.Greeting, 554, "5.7.1 No SMTP service here");
                break;
            case "ehlo 550":
                server.RejectAt(SmtpStage.Ehlo, 550, "5.7.1 Client host rejected");
                break;
            case "auth 535":
                server.RejectAt(SmtpStage.Auth, 535, "5.7.8 Authentication credentials invalid");
                break;
            case "auth 535 5.7.139":
                server.RejectAt(SmtpStage.Auth, 535, "5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Tenant.");
                break;
            case "mail from 451":
                server.RejectAt(SmtpStage.MailFrom, 451, "4.3.0 Try again later");
                break;
            case "mail from 550":
                server.RejectAt(SmtpStage.MailFrom, 550, "5.7.1 Sender address rejected");
                break;
            case "mail from 552":
                server.RejectAt(SmtpStage.MailFrom, 552, "5.3.4 Message size exceeds fixed limit");
                break;
            case "rcpt to 450":
                server.RejectRecipient(SmtpSendingHarness.Recipients[2], 450, "4.2.1 Mailbox busy, try later");
                break;
            case "data 451":
                server.RejectAt(SmtpStage.Data, 451, "4.3.0 Try later");
                break;
            case "data 554":
                server.RejectAt(SmtpStage.Data, 554, "5.5.1 Transaction failed");
                break;
            case "after content 452":
                server.RejectAt(SmtpStage.EndOfData, 452, "4.3.1 Insufficient system storage");
                break;
            case "after content 554":
                server.RejectAt(SmtpStage.EndOfData, 554, "5.7.1 Message rejected as spam");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(situation), situation, "Unknown situation.");
        }
    }

    /// <summary>取得一個目前沒有任何程式監聽的本機連接埠。</summary>
    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
