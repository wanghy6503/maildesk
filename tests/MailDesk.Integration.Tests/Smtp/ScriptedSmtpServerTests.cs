using System.Diagnostics;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace MailDesk.Integration.Tests.Smtp;

public sealed class ScriptedSmtpServerTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Accepted_message_is_captured_byte_for_byte_with_its_envelope_and_login()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server, authenticate: true);
        MimeMessage message = new TestMessageBuilder(21)
            .WithFrom("Alice Example", "alice@example.com")
            .WithTo("Bob Example", "bob@example.org")
            .WithCc("Carol Example", "carol@example.net")
            .WithTextBody(".A line that starts with a dot\r\n..and one with two dots\r\nPlain line\r\n")
            .Build()
            .Message;

        SendResult result = await client.SendAsync(message, _cancellationToken);

        ReceivedSmtpMessage received = await server.MessageReceived;
        Assert.Equal(SmtpMessageOutcome.Accepted, received.Outcome);
        Assert.Equal("alice@example.com", received.EnvelopeFrom);
        Assert.Equal(["bob@example.org", "carol@example.net"], received.EnvelopeRecipients);
        Assert.Equal(MimeBytes.Of(message), received.Data.ToArray());
        Assert.Equal("PLAIN", received.AuthenticationMechanism);
        Assert.Equal("sender@example.com", received.AuthenticatedUser);
        Assert.Contains("queued as", result.ResponseText, StringComparison.Ordinal);
        Assert.Empty(result.RejectedRecipients);
    }

    [Theory]
    [InlineData("PLAIN", "\0carol@example.net\0secret")]
    [InlineData("LOGIN", "carol@example.net\0secret")]
    [InlineData("XOAUTH2", "user=carol@example.net\u0001auth=Bearer fictional-access-token\u0001\u0001")]
    public async Task Authentication_mechanism_user_and_decoded_response_are_captured(string mechanism, string expectedResponse)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server, authenticate: false);
        SaslMechanism sasl = mechanism switch
        {
            "PLAIN" => new SaslMechanismPlain("carol@example.net", "secret"),
            "LOGIN" => new SaslMechanismLogin("carol@example.net", "secret"),
            _ => new SaslMechanismOAuth2("carol@example.net", "fictional-access-token"),
        };

        await client.AuthenticateAsync(sasl, _cancellationToken);
        await client.SendAsync(new TestMessageBuilder(22).Build().Message, _cancellationToken);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(mechanism, received.AuthenticationMechanism);
        Assert.Equal("carol@example.net", received.AuthenticatedUser);
        Assert.Equal(expectedResponse, received.AuthenticationResponse);
    }

    [Fact]
    public async Task Ehlo_advertises_exactly_the_configured_extensions()
    {
        await using ScriptedSmtpServer full = ScriptedSmtpServer.Start();
        await using ScriptedSmtpServer minimal = ScriptedSmtpServer.Start(new SmtpServerOptions
        {
            MaxSize = null,
            EightBitMime = false,
            Pipelining = false,
            AuthMechanisms = ["XOAUTH2"],
        });
        using SmtpClient fullClient = await ConnectAsync(full, authenticate: false);
        using SmtpClient minimalClient = await ConnectAsync(minimal, authenticate: false);

        Assert.True(fullClient.Capabilities.Contains(SmtpCapability.Size));
        Assert.Equal(10 * 1024 * 1024, fullClient.MaxSize);
        Assert.True(fullClient.Capabilities.Contains(SmtpCapability.EightBitMime));
        Assert.True(fullClient.Capabilities.Contains(SmtpCapability.Pipelining));
        Assert.Equal(["LOGIN", "PLAIN", "XOAUTH2"], fullClient.AuthenticationMechanisms.Order(StringComparer.Ordinal));

        Assert.False(minimalClient.Capabilities.Contains(SmtpCapability.Size));
        Assert.False(minimalClient.Capabilities.Contains(SmtpCapability.EightBitMime));
        Assert.False(minimalClient.Capabilities.Contains(SmtpCapability.Pipelining));
        Assert.Equal(["XOAUTH2"], minimalClient.AuthenticationMechanisms);
    }

    [Fact]
    public async Task Rejected_recipients_throw_by_default_and_are_listed_by_a_tolerant_request()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectRecipient("nobody@example.net", 550, "5.1.1 No such user");
        server.RejectRecipient("busy@example.net", 450, "4.2.1 Mailbox busy, try later");
        using SmtpClient client = await ConnectAsync(server, authenticate: false);
        MimeMessage message = new TestMessageBuilder(23)
            .WithTo("Bob Example", "bob@example.org")
            .WithTo("Nobody", "nobody@example.net")
            .WithTo("Busy", "busy@example.net")
            .Build()
            .Message;

        SmtpCommandException rejected = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(message, _cancellationToken));
        Assert.Equal(SmtpErrorCode.RecipientNotAccepted, rejected.ErrorCode);
        Assert.Equal(SmtpStatusCode.MailboxUnavailable, rejected.StatusCode);
        Assert.Equal("nobody@example.net", rejected.Mailbox?.Address);
        Assert.Empty(server.Messages);

        SendResult result = await client.SendAsync(new TolerantSendRequest(message), _cancellationToken);

        Assert.Equal(["bob@example.org"], result.AcceptedRecipients.Select(m => m.Address));
        Assert.Equal(["nobody@example.net", "busy@example.net"], result.RejectedRecipients.Select(m => m.Address));
        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(["bob@example.org"], received.EnvelopeRecipients);
    }

    [Theory]
    [InlineData(SmtpStage.Greeting, 554)]
    [InlineData(SmtpStage.Greeting, 421)]
    [InlineData(SmtpStage.Ehlo, 550)]
    [InlineData(SmtpStage.Auth, 535)]
    [InlineData(SmtpStage.MailFrom, 550)]
    [InlineData(SmtpStage.RcptTo, 450)]
    [InlineData(SmtpStage.Data, 554)]
    [InlineData(SmtpStage.EndOfData, 554)]
    [InlineData(SmtpStage.EndOfData, 452)]
    public async Task Rejection_at_a_stage_surfaces_through_mailkit_with_the_server_reply(SmtpStage stage, int code)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        string text = $"Rejected at {stage} by the test";
        server.RejectAt(stage, code, text);
        using var client = new SmtpClient();

        Exception? exception = await Record.ExceptionAsync(() => ConnectAuthenticateAndSendAsync(client, server));

        Assert.NotNull(exception);
        Assert.Contains(text, exception.Message, StringComparison.Ordinal);
        if (stage == SmtpStage.Auth)
        {
            Assert.IsType<AuthenticationException>(exception);
        }
        else
        {
            Assert.Equal(code, (int)Assert.IsType<SmtpCommandException>(exception).StatusCode);
        }

        if (stage == SmtpStage.EndOfData)
        {
            Assert.Equal(SmtpMessageOutcome.Rejected, Assert.Single(server.Messages).Outcome);
        }
        else
        {
            Assert.Empty(server.Messages);
        }
    }

    [Theory]
    [InlineData(SmtpStage.Greeting)]
    [InlineData(SmtpStage.Ehlo)]
    [InlineData(SmtpStage.Auth)]
    [InlineData(SmtpStage.MailFrom)]
    [InlineData(SmtpStage.RcptTo)]
    [InlineData(SmtpStage.Data)]
    public async Task Drop_at_a_stage_surfaces_as_a_lost_connection(SmtpStage stage)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(stage);
        using var client = new SmtpClient();

        Exception? exception = await Record.ExceptionAsync(() => ConnectAuthenticateAndSendAsync(client, server));

        Assert.True(exception is SmtpProtocolException or IOException, $"Expected a lost connection, got: {exception}");
        Assert.Equal(stage, await server.ConnectionDropped);
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task Drop_after_the_complete_body_fails_the_send_although_the_server_has_the_whole_message()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(SmtpStage.EndOfData);
        using SmtpClient client = await ConnectAsync(server, authenticate: true);
        MimeMessage message = new TestMessageBuilder(24).WithAttachment("report.bin", 20_000).Build().Message;

        Exception? exception = await Record.ExceptionAsync(() => client.SendAsync(message, _cancellationToken));

        Assert.True(exception is SmtpProtocolException or IOException, $"Expected a lost connection, got: {exception}");
        Assert.Equal(SmtpStage.EndOfData, await server.ConnectionDropped);
        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(SmtpMessageOutcome.Dropped, received.Outcome);
        Assert.Equal(MimeBytes.Of(message), received.Data.ToArray());
    }

    [Fact]
    public async Task Drop_in_the_middle_of_the_body_leaves_no_complete_message()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropInBody(afterBytes: 4_000);
        using SmtpClient client = await ConnectAsync(server, authenticate: true);
        MimeMessage message = new TestMessageBuilder(25).WithAttachment("report.bin", 50_000).Build().Message;

        Exception? exception = await Record.ExceptionAsync(() => client.SendAsync(message, _cancellationToken));

        Assert.True(exception is SmtpProtocolException or IOException, $"Expected a lost connection, got: {exception}");
        Assert.Equal(SmtpStage.Body, await server.ConnectionDropped);
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task Delayed_reply_holds_the_client_for_at_least_the_delay()
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(400);
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DelayReply(SmtpStage.EndOfData, delay);
        using SmtpClient client = await ConnectAsync(server, authenticate: true);

        var stopwatch = Stopwatch.StartNew();
        await client.SendAsync(new TestMessageBuilder(26).Build().Message, _cancellationToken);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed >= delay - TimeSpan.FromMilliseconds(20), $"Send finished after {stopwatch.Elapsed}, before the {delay} delay.");
        Assert.Equal(SmtpMessageOutcome.Accepted, Assert.Single(server.Messages).Outcome);
    }

    private async Task<SmtpClient> ConnectAsync(ScriptedSmtpServer server, bool authenticate)
    {
        var client = new SmtpClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        if (authenticate)
        {
            await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        }

        return client;
    }

    private async Task ConnectAuthenticateAndSendAsync(SmtpClient client, ScriptedSmtpServer server)
    {
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        await client.SendAsync(new TestMessageBuilder(27).Build().Message, _cancellationToken);
    }

    /// <summary>不因個別收件者被拒而中止寄送，被拒的收件者改由寄送結果回報。</summary>
    private sealed class TolerantSendRequest(MimeMessage message) : SmtpSendRequest(message)
    {
        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response)
        {
        }
    }
}
