using System.Security.Cryptography.X509Certificates;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.ProtocolTesting.Tls;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>
/// TLS 與憑證放行：自簽憑證的 TLS 測試伺服器（終止 TLS 後轉送到 Dovecot 或 SMTP 測試伺服器）。
/// 作業系統不信任自簽憑證，所以只有放行的指紋精確相等時才接受；STARTTLS 不被支援時不退回明文。
/// </summary>
public sealed class TlsCertificateTests(DovecotFixture fixture)
{
    private static readonly string OtherFingerprint = new('0', 64);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_a_pin_the_self_signed_certificate_is_untrusted_and_described_for_the_user()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("mail.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);
        var credentials = new TestCredentialSource(account.Password);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Imap(credentials).ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.SslOnConnect),
            _cancellationToken));

        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Error.Reason);
        Assert.Equal(MailErrorCategory.Authentication, error.Error.Category);
        ServerCertificateInfo info = Assert.IsType<ServerCertificateInfo>(error.Error.Certificate);
        Assert.Equal(TestCertificates.Sha256(certificate), info.Sha256);
        Assert.Matches("^[0-9a-f]{64}$", info.Sha256);
        Assert.Equal(CertificateProblems.ChainInvalid, info.Problems);
        Assert.Equal("CN=mail.example.net", info.Subject);
        Assert.Equal("CN=mail.example.net", info.Issuer);
        Assert.Equal(new DateTimeOffset(certificate.NotBefore.ToUniversalTime()), info.NotBefore);
        Assert.Equal(new DateTimeOffset(certificate.NotAfter.ToUniversalTime()), info.NotAfter);

        // 憑證在驗證之前就被拒絕：沒有取得任何憑證（伺服器端可能已認為交握完成，用戶端隨即中止）
        Assert.Equal(0, credentials.Requests);
    }

    [Fact]
    public async Task The_pinned_fingerprint_is_accepted_and_the_connection_works()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("mail.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);

        await using ImapSession session = await ProtocolTestSupport.Imap(new TestCredentialSource(account.Password)).ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.SslOnConnect, TestCertificates.Sha256(certificate)),
            _cancellationToken);
        FolderListing listing = await session.ListFoldersAsync(_cancellationToken);

        Assert.Contains(listing.Folders, f => f.Path == "INBOX");
        Assert.Equal(1, relay.Handshakes);
    }

    [Fact]
    public async Task A_different_pinned_fingerprint_is_rejected_and_reports_the_actual_one()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("mail.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Imap(new TestCredentialSource(account.Password)).ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.SslOnConnect, OtherFingerprint),
            _cancellationToken));

        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Error.Reason);
        Assert.Equal(TestCertificates.Sha256(certificate), error.Error.Certificate?.Sha256);
    }

    [Fact]
    public async Task A_name_mismatch_is_reported_and_a_pin_still_accepts_the_exact_certificate()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("mail.example.net", "mail.example.net");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);
        ImapConnector connector = ProtocolTestSupport.Imap(new TestCredentialSource(account.Password));

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.SslOnConnect),
            _cancellationToken));
        await using ImapSession pinned = await connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.SslOnConnect, TestCertificates.Sha256(certificate)),
            _cancellationToken);

        Assert.Equal(CertificateProblems.NameMismatch | CertificateProblems.ChainInvalid, error.Error.Certificate?.Problems);
        Assert.True(pinned.IsConnected);
    }

    [Fact]
    public async Task Starttls_upgrades_the_connection_before_signing_in_and_follows_the_same_pinning_rule()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("mail.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate, TlsRelayMode.ImapStartTls);
        ImapConnector connector = ProtocolTestSupport.Imap(new TestCredentialSource(account.Password));

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.StartTls),
            _cancellationToken));
        await using ImapSession session = await connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(relay.Host, relay.Port, account.UserName, ConnectionSecurity.StartTls, TestCertificates.Sha256(certificate)),
            _cancellationToken);
        FolderServerState inbox = await session.ExamineAsync("INBOX", _cancellationToken);

        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Error.Reason);
        Assert.Equal(0, inbox.Count);
    }

    [Fact]
    public async Task Starttls_that_the_server_does_not_offer_fails_without_falling_back_to_plain_text()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        var credentials = new TestCredentialSource(account.Password);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => ProtocolTestSupport.Imap(credentials).ConnectAsync(
            ProtocolTestSupport.PasswordSettings(proxy.Host, proxy.Port, account.UserName, ConnectionSecurity.StartTls),
            _cancellationToken));

        Assert.Equal(MailErrorReason.UnexpectedResponse, error.Error.Reason);
        Assert.Equal("STARTTLS not supported", error.Error.Diagnostic);
        Assert.Equal(0, credentials.Requests);
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.StartsWith("AUTHENTICATE", StringComparison.Ordinal) || c.StartsWith("LOGIN", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Smtp_follows_the_same_certificate_rule()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("smtp.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(server.Host, server.Port, certificate);
        SmtpConnector connector = ProtocolTestSupport.Smtp(new TestCredentialSource("fictional-password"));

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => connector.ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(relay.Host, relay.Port, "sender@example.com", ConnectionSecurity.SslOnConnect),
            _cancellationToken));
        await using SmtpSession session = await connector.ConnectAsync(
            ProtocolTestSupport.SmtpPasswordSettings(relay.Host, relay.Port, "sender@example.com", ConnectionSecurity.SslOnConnect, TestCertificates.Sha256(certificate)),
            _cancellationToken);
        await session.DisconnectAsync(_cancellationToken);

        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Error.Reason);
        Assert.Equal(TestCertificates.Sha256(certificate), error.Error.Certificate?.Sha256);
        Assert.Equal(CertificateProblems.ChainInvalid, error.Error.Certificate?.Problems);
        Assert.Empty(server.Messages);
    }
}
