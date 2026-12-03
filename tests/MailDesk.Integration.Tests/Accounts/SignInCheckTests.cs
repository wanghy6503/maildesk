using System.Security.Cryptography.X509Certificates;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.ProtocolTesting.Tls;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Accounts;

/// <summary>
/// 登入檢查對 Dovecot 與 SMTP 測試伺服器：只確認可以登入，不寄送任何郵件（SMTP 伺服器沒有收到 MAIL、RCPT、DATA）；
/// 錯誤的密碼、不受信任的憑證與停滯的步驟各自回報正確的類別與原因；放行憑證後重新檢查成功。
/// </summary>
public sealed class SignInCheckTests(DovecotFixture fixture)
{
    private static readonly string[] MailCommands = ["MAIL", "RCPT", "DATA"];

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_successful_check_lists_the_folders_logs_out_and_sends_no_mail()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy imap = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy smtpProxy = FaultProxy.Start(smtp.Host, smtp.Port, ProxyProtocol.Smtp);

        SignInCheckResult result = await Check(new TestCredentialSource(account.Password)).CheckAsync(
            Settings(account, imap.Host, imap.Port, smtpProxy.Host, smtpProxy.Port),
            _cancellationToken);

        Assert.True(result.Succeeded, result.ToString());
        IReadOnlyList<string> imapCommands = imap.Transcript.CommandsAfterLogin(1);
        Assert.Contains(imapCommands, command => command.StartsWith("LIST", StringComparison.Ordinal));
        Assert.Equal("LOGOUT", imapCommands[^1]);
        Assert.DoesNotContain(imapCommands, command => command.StartsWith("SELECT", StringComparison.Ordinal) || command.StartsWith("EXAMINE", StringComparison.Ordinal));
        Assert.Equal(["EHLO [127.0.0.1]", "AUTH PLAIN ***", "QUIT"], smtpProxy.Transcript.ClientCommands());
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task Rejected_passwords_are_reported_for_each_server_without_any_mail_command()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.RejectAt(SmtpStage.Auth, 535, "5.7.8 Authentication credentials invalid");
        await using FaultProxy smtpProxy = FaultProxy.Start(smtp.Host, smtp.Port, ProxyProtocol.Smtp);

        SignInCheckResult result = await Check(new TestCredentialSource("a-wrong-password")).CheckAsync(
            Settings(account, fixture.Server.Host, fixture.Server.Port, smtpProxy.Host, smtpProxy.Port),
            _cancellationToken);

        Assert.Equal(MailErrorReason.CredentialRejected, result.Incoming.Error?.Reason);
        Assert.Equal(MailErrorCategory.Authentication, result.Incoming.Error?.Category);
        Assert.Equal(MailErrorReason.CredentialRejected, result.Outgoing.Error?.Reason);
        Assert.Null(result.Incoming.UntrustedCertificate);
        Assert.DoesNotContain(smtpProxy.Transcript.ClientCommands(), command => MailCommands.Any(name => command.StartsWith(name, StringComparison.OrdinalIgnoreCase)));
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task Untrusted_certificates_are_described_for_review_and_the_check_passes_once_they_are_pinned()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 imapCertificate = TestCertificates.CreateSelfSigned("imap.example.net", "127.0.0.1");
        using X509Certificate2 smtpCertificate = TestCertificates.CreateSelfSigned("smtp.example.net", "127.0.0.1");
        await using TlsRelay imap = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, imapCertificate);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using TlsRelay smtpRelay = TlsRelay.Start(smtp.Host, smtp.Port, smtpCertificate);
        MailSignInCheck check = Check(new TestCredentialSource(account.Password));

        SignInCheckResult untrusted = await check.CheckAsync(
            Settings(account, imap.Host, imap.Port, smtpRelay.Host, smtpRelay.Port, ConnectionSecurity.SslOnConnect),
            _cancellationToken);

        Assert.Equal(MailErrorReason.CertificateUntrusted, untrusted.Incoming.Error?.Reason);
        Assert.Equal(TestCertificates.Sha256(imapCertificate), untrusted.Incoming.UntrustedCertificate?.Sha256);
        Assert.Equal("CN=imap.example.net", untrusted.Incoming.UntrustedCertificate?.Subject);
        Assert.Equal(CertificateProblems.ChainInvalid, untrusted.Incoming.UntrustedCertificate?.Problems);
        Assert.Equal(MailErrorReason.CertificateUntrusted, untrusted.Outgoing.Error?.Reason);
        Assert.Equal(TestCertificates.Sha256(smtpCertificate), untrusted.Outgoing.UntrustedCertificate?.Sha256);

        SignInCheckResult pinned = await check.CheckAsync(
            Settings(
                account,
                imap.Host,
                imap.Port,
                smtpRelay.Host,
                smtpRelay.Port,
                ConnectionSecurity.SslOnConnect,
                untrusted.Incoming.UntrustedCertificate!.Sha256,
                untrusted.Outgoing.UntrustedCertificate!.Sha256),
            _cancellationToken);

        Assert.True(pinned.Succeeded, pinned.ToString());
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task A_step_that_does_not_finish_in_thirty_seconds_fails_as_a_timeout_without_affecting_the_other_server()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy imap = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        ProxyRule stalled = imap.AddRule(new ProxyRule("LIST", ProxyAction.StallBeforeReply));
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        var clock = new ManualClock(DateTimeOffset.UtcNow);

        Task<SignInCheckResult> checking = Check(new TestCredentialSource(account.Password), clock).CheckAsync(
            Settings(account, imap.Host, imap.Port, smtp.Host, smtp.Port),
            _cancellationToken);
        await stalled.Fired.WaitAsync(SyncHarness.Timeout, _cancellationToken);
        clock.Advance(MailSignInCheck.StepTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(200, _cancellationToken);
        Assert.False(checking.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        SignInCheckResult result = await checking.WaitAsync(SyncHarness.Timeout, _cancellationToken);

        Assert.Equal(MailErrorReason.TimedOut, result.Incoming.Error?.Reason);
        Assert.Equal(MailErrorCategory.Network, result.Incoming.Error?.Category);
        Assert.True(result.Outgoing.Succeeded);
    }

    private static MailSignInCheck Check(TestCredentialSource credentials, TimeProvider? time = null) =>
        new(ProtocolTestSupport.Imap(credentials), ProtocolTestSupport.Smtp(credentials), time ?? TimeProvider.System, NullLogger<MailSignInCheck>.Instance);

    private static AccountConnectionSettings Settings(
        ImapTestAccount account,
        string imapHost,
        int imapPort,
        string smtpHost,
        int smtpPort,
        ConnectionSecurity security = ConnectionSecurity.None,
        string? imapPin = null,
        string? smtpPin = null)
    {
        SecretId password = SecretId.New();
        return new AccountConnectionSettings(
            new ServerSettings(imapHost, imapPort, security, account.UserName, AuthenticationMethod.Password, password, imapPin),
            new ServerSettings(smtpHost, smtpPort, security, account.UserName, AuthenticationMethod.Password, password, smtpPin));
    }
}
