using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>SMTP 的連線建立只做到登入：EHLO 名稱固定為 <c>[127.0.0.1]</c>、驗證後結束，伺服器沒有收到 MAIL、RCPT、DATA。</summary>
public sealed class SmtpConnectorTests
{
    private const string UserName = "sender@example.com";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Password_sign_in_sends_ehlo_with_the_loopback_literal_authenticates_and_quits_without_any_mail_command()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        var credentials = new TestCredentialSource("fictional-password");

        await using (SmtpSession session = await ProtocolTestSupport.Smtp(credentials).ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(proxy.Host, proxy.Port, UserName),
            _cancellationToken))
        {
            Assert.True(session.IsConnected);
            await session.DisconnectAsync(_cancellationToken);
            Assert.False(session.IsConnected);
        }

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Equal(["EHLO [127.0.0.1]", "AUTH PLAIN ***", "QUIT"], commands);
        Assert.DoesNotContain(commands, c => c.StartsWith("MAIL", StringComparison.OrdinalIgnoreCase) || c.StartsWith("RCPT", StringComparison.OrdinalIgnoreCase) || c == "DATA");
        Assert.Empty(server.Messages);
        Assert.Empty(credentials.Rejected);
    }

    [Fact]
    public async Task Oauth_signs_in_with_xoauth2()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        AccountConnectionSettings settings = ProtocolTestSupport.OAuthSettings("imap.example.com", 993, proxy.Host, proxy.Port, UserName);

        await using (SmtpSession session = await ProtocolTestSupport.Smtp(new TestCredentialSource("unused")).ConnectAsync(settings, _cancellationToken))
        {
            await session.DisconnectAsync(_cancellationToken);
        }

        Assert.Equal(["EHLO [127.0.0.1]", "AUTH XOAUTH2 ***", "QUIT"], proxy.Transcript.ClientCommands());
    }

    [Fact]
    public async Task A_rejected_password_is_credential_rejected_and_handed_back()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectAt(SmtpStage.Auth, 535, "5.7.8 Authentication credentials invalid");
        var credentials = new TestCredentialSource("fictional-password");

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Smtp(credentials).ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(server.Host, server.Port, UserName),
            _cancellationToken));

        Assert.Equal(MailErrorReason.CredentialRejected, error.Error.Reason);
        Assert.Equal("AUTH 535", error.Error.Diagnostic);
        (MailService service, MailCredential rejected) = Assert.Single(credentials.Rejected);
        Assert.Equal(MailService.Outgoing, service);
        Assert.IsType<PasswordCredential>(rejected);
    }

    [Fact]
    public async Task A_temporary_authentication_failure_is_a_server_error_and_the_credential_is_kept()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectAt(SmtpStage.Auth, 454, "4.7.0 Temporary authentication failure");
        var credentials = new TestCredentialSource("fictional-password");

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Smtp(credentials).ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(server.Host, server.Port, UserName),
            _cancellationToken));

        Assert.Equal(MailErrorReason.ServerUnavailable, error.Error.Reason);
        Assert.Empty(credentials.Rejected);
    }

    [Fact]
    public async Task A_server_that_only_offers_oauth_cannot_take_a_password_and_nothing_is_sent()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { AuthMechanisms = ["XOAUTH2"] });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Smtp(new TestCredentialSource("fictional-password")).ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(proxy.Host, proxy.Port, UserName),
            _cancellationToken));

        Assert.Equal(MailErrorReason.ProtocolDisabled, error.Error.Reason);
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.StartsWith("AUTH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rejected_greeting_is_classified_by_its_status_code()
    {
        await using ScriptedSmtpServer busy = ScriptedSmtpServer.Start();
        busy.RejectAt(SmtpStage.Greeting, 421, "4.3.2 Service not available");
        await using ScriptedSmtpServer refused = ScriptedSmtpServer.Start();
        refused.RejectAt(SmtpStage.Greeting, 554, "5.7.1 No SMTP service here");
        SmtpConnector connector = ProtocolTestSupport.Smtp(new TestCredentialSource("fictional-password"));

        MailErrorException temporary = await Assert.ThrowsAsync<MailErrorException>(() =>
            connector.ConnectAsync(ProtocolTestSupport.SmtpPasswordSettings(busy.Host, busy.Port, UserName), _cancellationToken));
        MailErrorException permanent = await Assert.ThrowsAsync<MailErrorException>(() =>
            connector.ConnectAsync(ProtocolTestSupport.SmtpPasswordSettings(refused.Host, refused.Port, UserName), _cancellationToken));

        Assert.Equal(MailErrorReason.ServerUnavailable, temporary.Error.Reason);
        Assert.Equal(MailErrorReason.AccessBlocked, permanent.Error.Reason);
    }
}
