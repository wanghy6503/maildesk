using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailDesk.Integration.Tests.Proxy;

public sealed class SmtpFaultProxyTests
{
    private const string SenderPassword = "s3cret-for-tests";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Smtp_transcript_masks_credentials_and_elides_the_message_body()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy);

        await client.SendAsync(new TestMessageBuilder(11).WithSubject("Body content marker").Build().Message, _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Contains(commands, c => c.StartsWith("AUTH ", StringComparison.Ordinal) && c.EndsWith(" ***", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("MAIL FROM:<", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("RCPT TO:<", StringComparison.Ordinal));
        Assert.Contains("DATA", commands);
        Assert.Contains(".", commands);
        Assert.Contains("QUIT", commands);
        IReadOnlyList<TranscriptEntry> entries = proxy.Transcript.Entries;
        Assert.DoesNotContain(entries, e => e.Text.Contains(SenderPassword, StringComparison.Ordinal));
        Assert.DoesNotContain(entries, e => e.Text.Contains("Body content marker", StringComparison.Ordinal));
        TranscriptEntry body = Assert.Single(entries, e => e.Kind == TranscriptEntryKind.Literal);
        Assert.Matches(@"^<literal \d+ bytes>$", body.Text);
        Assert.Single(server.Messages);
    }

    [Fact]
    public async Task Lost_reply_after_the_body_hides_a_message_the_server_accepted()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        ProxyRule rule = proxy.AddRule(new ProxyRule(".", ProxyAction.CutBeforeReply));
        using SmtpClient client = await ConnectAsync(proxy);

        Exception? exception = await Record.ExceptionAsync(() => client.SendAsync(new TestMessageBuilder(12).Build().Message, _cancellationToken));

        Assert.True(exception is SmtpProtocolException or IOException, $"Expected a lost connection, got: {exception}");
        await rule.Fired;
        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal(SmtpMessageOutcome.Accepted, received.Outcome);
    }

    private async Task<SmtpClient> ConnectAsync(FaultProxy proxy)
    {
        var client = new SmtpClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", SenderPassword, _cancellationToken);
        return client;
    }
}
