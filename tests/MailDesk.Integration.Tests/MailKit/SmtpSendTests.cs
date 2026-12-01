using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// SMTP 寄送：結果物件、收件者被拒時的預設行為、MailDesk「任何收件者被拒就在 DATA 之前中止」的寫法、逐一收件者的結果，
/// 明確信封與 Bcc、PIPELINING 與 SIZE。
/// </summary>
public sealed class SmtpSendTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Successful_send_returns_an_smtp_send_result_with_status_text_and_every_accepted_recipient()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);
        MimeMessage message = new TestMessageBuilder(100).WithTo("Bob Example", "bob@example.org").WithCc("Carol Example", "carol@example.net").Build().Message;
        message.Bcc.Add(new MailboxAddress("Dave Example", "dave@example.com"));

        SendResult result = await client.SendAsync(message, _cancellationToken);

        SmtpSendResult smtp = Assert.IsType<SmtpSendResult>(result);
        Assert.Equal(SmtpStatusCode.Ok, smtp.StatusCode);
        Assert.Equal("2.0.0 Ok: queued as MD000001", smtp.ResponseText);
        Assert.Equal(["bob@example.org", "carol@example.net", "dave@example.com"], smtp.AcceptedRecipients.Select(m => m.Address));
        Assert.Empty(smtp.RejectedRecipients);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task By_default_a_rejected_recipient_throws_sends_rset_and_never_sends_data(bool pipelining)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { Pipelining = pipelining });
        server.RejectRecipient("nobody@example.net", 550, "5.1.1 No such user");
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);

        SmtpCommandException exception = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(ThreeRecipients(), _cancellationToken));

        Assert.Equal((SmtpErrorCode.RecipientNotAccepted, SmtpCommand.RcptTo), (exception.ErrorCode, exception.Command));
        Assert.Equal("nobody@example.net", exception.Mailbox?.Address);
        Assert.Equal((CommandErrorType.Rejected, false), (exception.ErrorType, exception.IsTransient));

        // 有 PIPELINING 時三個 RCPT TO 一起送出，所有回覆都讀完才擲出；沒有時在第一個被拒的收件者就停止
        string[] expected = pipelining
            ? ["MAIL FROM:<alice@example.com>", "RCPT TO:<bob@example.org>", "RCPT TO:<nobody@example.net>", "RCPT TO:<carol@example.net>", "RSET"]
            : ["MAIL FROM:<alice@example.com>", "RCPT TO:<bob@example.org>", "RCPT TO:<nobody@example.net>", "RSET"];
        AssertCommands(expected, proxy);
        Assert.Empty(server.Messages);
        Assert.True(client.IsConnected);
        await client.SendAsync(new TestMessageBuilder(101).Build().Message, _cancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task All_or_nothing_request_collects_every_rejection_and_aborts_before_data(bool pipelining)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { Pipelining = pipelining });
        server.RejectRecipient("nobody@example.net", 550, "5.1.1 No such user");
        server.RejectRecipient("busy@example.net", 450, "4.2.1 Mailbox busy, try later");
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);
        MailboxAddress[] recipients =
        [
            MailboxAddress.Parse("bob@example.org"),
            MailboxAddress.Parse("nobody@example.net"),
            MailboxAddress.Parse("carol@example.net"),
            MailboxAddress.Parse("busy@example.net"),
        ];
        var request = new AllOrNothingSendRequest(new TestMessageBuilder(102).Build().Message, MailboxAddress.Parse("alice@example.com"), recipients);

        SmtpCommandException exception = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(request, _cancellationToken));

        Assert.Equal(SmtpErrorCode.RecipientNotAccepted, exception.ErrorCode);
        Assert.Equal(
            [("bob@example.org", 250), ("nobody@example.net", 550), ("carol@example.net", 250), ("busy@example.net", 450)],
            request.Outcomes.Select(o => (o.Recipient.Address, (int)o.Status)));
        AssertCommands(
            [
                "MAIL FROM:<alice@example.com>",
                "RCPT TO:<bob@example.org>",
                "RCPT TO:<nobody@example.net>",
                "RCPT TO:<carol@example.net>",
                "RCPT TO:<busy@example.net>",
                "RSET",
            ],
            proxy);
        Assert.Empty(server.Messages);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Tolerant_request_sends_to_the_accepted_recipients_and_reports_each_rejection()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectRecipient("nobody@example.net", 550, "5.1.1 No such user");
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);
        var request = new TolerantSendRequest(ThreeRecipients());

        SendResult result = await client.SendAsync(request, _cancellationToken);

        Assert.Equal(["bob@example.org", "carol@example.net"], result.AcceptedRecipients.Select(m => m.Address));
        Assert.Equal(["nobody@example.net"], result.RejectedRecipients.Select(m => m.Address));
        Assert.Equal([("nobody@example.net", "5.1.1 No such user")], request.Rejections);
        Assert.Equal(["bob@example.org", "carol@example.net"], Assert.Single(server.Messages).EnvelopeRecipients);
    }

    [Fact]
    public async Task Explicit_envelope_replaces_the_header_addresses_and_leaves_the_content_unchanged()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);
        MimeMessage message = new TestMessageBuilder(103).WithFrom("Alice Example", "alice@example.com").WithTo("Bob Example", "bob@example.org").Build().Message;

        await client.SendAsync(message, MailboxAddress.Parse("bounces@example.com"), [MailboxAddress.Parse("dave@example.com")], _cancellationToken);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal("bounces@example.com", received.EnvelopeFrom);
        Assert.Equal(["dave@example.com"], received.EnvelopeRecipients);
        Assert.Equal(MimeBytes.Of(message), received.Data.ToArray());
    }

    [Fact]
    public async Task Bcc_recipients_get_rcpt_to_but_the_bcc_header_is_not_transmitted_or_removed_from_the_message()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);
        MimeMessage message = new TestMessageBuilder(104).WithTo("Bob Example", "bob@example.org").Build().Message;
        message.Bcc.Add(new MailboxAddress("Hidden", "hidden@example.net"));
        byte[] withBcc = MimeBytes.Of(message);

        await client.SendAsync(message, _cancellationToken);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(["bob@example.org", "hidden@example.net"], received.EnvelopeRecipients);
        string data = System.Text.Encoding.UTF8.GetString(received.Data.Span);
        Assert.DoesNotContain("Bcc:", data, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hidden@example.net", data, StringComparison.Ordinal);
        Assert.Single(message.Bcc);
        Assert.Equal(withBcc, MimeBytes.Of(message));
    }

    [Fact]
    public async Task Pipelining_sends_mail_from_and_every_rcpt_to_before_reading_replies_and_data_separately()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DelayReply(SmtpStage.MailFrom, TimeSpan.FromMilliseconds(300));
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);

        await client.SendAsync(ThreeRecipients(), _cancellationToken);

        // MAIL FROM 的回覆被延遲，所有 RCPT TO 仍在它之前送出；DATA 則等所有回覆讀完才送
        Assert.Equal(
            [
                "C: MAIL FROM:<alice@example.com>",
                "C: RCPT TO:<bob@example.org>",
                "C: RCPT TO:<nobody@example.net>",
                "C: RCPT TO:<carol@example.net>",
                "S: 250 2.1.0 Ok",
                "S: 250 2.1.5 Ok",
                "S: 250 2.1.5 Ok",
                "S: 250 2.1.5 Ok",
                "C: DATA",
            ],
            proxy.Transcript.Entries
                .SkipWhile(e => e.Command?.StartsWith("MAIL FROM", StringComparison.Ordinal) != true)
                .Take(9)
                .Select(e => (e.Direction == TranscriptDirection.ClientToServer ? "C: " : "S: ") + WithoutSize(e.Text)));
    }

    [Fact]
    public async Task Size_is_declared_in_mail_from_but_mailkit_does_not_enforce_the_advertised_limit()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { MaxSize = 1000 });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);
        MimeMessage message = new TestMessageBuilder(105).WithAttachment("big.bin", 3000).Build().Message;
        long size = MimeBytes.Of(message).LongLength;

        await client.SendAsync(message, _cancellationToken);

        Assert.Equal(1000, client.MaxSize);
        Assert.Contains($"MAIL FROM:<{message.From.Mailboxes.Single().Address}> SIZE={size}", proxy.Transcript.ClientCommands());
        Assert.Single(server.Messages);
    }

    [Fact]
    public async Task Size_rejection_at_mail_from_is_reported_as_sender_not_accepted()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { MaxSize = 1000 });
        server.RejectAt(SmtpStage.MailFrom, 552, "5.3.4 Message size exceeds fixed limit");
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);

        SmtpCommandException exception = await Assert.ThrowsAsync<SmtpCommandException>(
            () => client.SendAsync(new TestMessageBuilder(106).WithAttachment("big.bin", 3000).Build().Message, _cancellationToken));

        // 大小超過限制被當成「寄件者不被接受」；要辨識大小問題得看狀態碼 552 或增強狀態碼 5.3.4
        Assert.Equal(SmtpErrorCode.SenderNotAccepted, exception.ErrorCode);
        Assert.Equal(SmtpStatusCode.ExceededStorageAllocation, exception.StatusCode);
        Assert.Equal(CommandErrorType.QuotaExceeded, exception.ErrorType);
        Assert.Equal("5.3.4 Message size exceeds fixed limit", exception.ResponseText);
    }

    private static MimeMessage ThreeRecipients() =>
        new TestMessageBuilder(107)
            .WithFrom("Alice Example", "alice@example.com")
            .WithTo("Bob Example", "bob@example.org")
            .WithTo("Nobody", "nobody@example.net")
            .WithTo("Carol Example", "carol@example.net")
            .Build()
            .Message;

    /// <summary>從第一個 MAIL FROM 起的命令（MAIL FROM 去掉 SIZE 參數）必須是這些，而且 RSET 之前沒有送出 DATA。</summary>
    private static void AssertCommands(string[] expected, FaultProxy proxy)
    {
        string[] commands = [.. proxy.Transcript.ClientCommands().SkipWhile(c => !c.StartsWith("MAIL FROM", StringComparison.Ordinal)).Select(WithoutSize)];
        Assert.Equal(expected, commands.Take(expected.Length));
        Assert.DoesNotContain("DATA", commands.TakeWhile(c => c != "RSET"));
    }

    private static string WithoutSize(string line)
    {
        int size = line.IndexOf(" SIZE=", StringComparison.Ordinal);
        return line.StartsWith("MAIL FROM", StringComparison.Ordinal) && size > 0 ? line[..size] : line;
    }

    private async Task<SmtpClient> ConnectAsync(string host, int port)
    {
        var client = new SmtpClient();
        await client.ConnectAsync(host, port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        return client;
    }

    /// <summary>
    /// MailDesk 的寄送規則：任何收件者被拒，就在送出郵件內容之前中止整次提交。
    /// 等每一位收件者都有回覆後才擲出，因此例外前已取得每一位收件者的結果；擲出的仍是 SmtpCommandException，MailKit 會送出 RSET。
    /// </summary>
    private sealed class AllOrNothingSendRequest(MimeMessage message, MailboxAddress sender, IReadOnlyList<MailboxAddress> recipients)
        : SmtpSendRequest(message, sender, recipients)
    {
        private readonly List<(MailboxAddress Recipient, SmtpStatusCode Status)> _outcomes = [];

        public IReadOnlyList<(MailboxAddress Recipient, SmtpStatusCode Status)> Outcomes => _outcomes;

        public override void OnRecipientAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

        private void Record(MailboxAddress recipient, SmtpResponse response)
        {
            _outcomes.Add((recipient, response.StatusCode));
            if (_outcomes.Count < recipients.Count)
            {
                return;
            }

            (MailboxAddress Recipient, SmtpStatusCode Status)[] rejected = [.. _outcomes.Where(o => (int)o.Status >= 400)];
            if (rejected.Length > 0)
            {
                throw new SmtpCommandException(
                    SmtpErrorCode.RecipientNotAccepted,
                    rejected[0].Status,
                    rejected[0].Recipient,
                    $"{rejected.Length} of {recipients.Count} recipients were rejected.");
            }
        }
    }

    /// <summary>不因個別收件者被拒而中止，改由寄送結果與回呼回報被拒的收件者。</summary>
    private sealed class TolerantSendRequest(MimeMessage message) : SmtpSendRequest(message)
    {
        public List<(string Address, string Text)> Rejections { get; } = [];

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) =>
            Rejections.Add((recipient.Address, response.ResponseText));
    }
}
