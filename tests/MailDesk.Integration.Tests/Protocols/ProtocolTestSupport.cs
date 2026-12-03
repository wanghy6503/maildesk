using System.Net;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>
/// 連線建立的憑證替身：依設定的驗證方式回傳固定的密碼或假的 access token，並記錄被交回的憑證。
/// 真正的實作（機密儲存與 OAuth 的權杖管理）不在這些測試的範圍。
/// </summary>
internal sealed class TestCredentialSource(string password, string accessToken = "fictional-access-token") : IMailCredentialSource
{
    private readonly Lock _lock = new();
    private readonly List<(MailService Service, MailCredential Credential)> _rejected = [];

    public int Requests { get; private set; }

    public IReadOnlyList<(MailService Service, MailCredential Credential)> Rejected
    {
        get
        {
            lock (_lock)
            {
                return [.. _rejected];
            }
        }
    }

    public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default)
    {
        Requests++;
        ServerSettings server = service == MailService.Incoming ? settings.Incoming : settings.Outgoing;
        MailCredential credential = server.Authentication == AuthenticationMethod.OAuth2
            ? new AccessTokenCredential(server.UserName, accessToken, DateTimeOffset.UtcNow.AddHours(1))
            : new PasswordCredential(server.UserName, password);
        return ValueTask.FromResult(credential);
    }

    public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected)
    {
        lock (_lock)
        {
            _rejected.Add((service, rejected));
        }
    }
}

/// <summary>協定配接器的整合測試共用的設定與建立方式。</summary>
internal static class ProtocolTestSupport
{
    /// <summary>以密碼登入的連線設定；寄信伺服器的值只是合法的佔位。</summary>
    public static AccountConnectionSettings PasswordSettings(
        string host,
        int port,
        string userName,
        ConnectionSecurity security = ConnectionSecurity.None,
        string? pinnedCertificate = null) =>
        new(
            new ServerSettings(host, port, security, userName, AuthenticationMethod.Password, SecretId.New(), pinnedCertificate),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, userName, AuthenticationMethod.Password, SecretId.New()));

    /// <summary>寄信伺服器以密碼登入的連線設定；收信伺服器的值只是合法的佔位。</summary>
    public static AccountConnectionSettings SmtpPasswordSettings(
        string host,
        int port,
        string userName,
        ConnectionSecurity security = ConnectionSecurity.None,
        string? pinnedCertificate = null) =>
        new(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, userName, AuthenticationMethod.Password, SecretId.New()),
            new ServerSettings(host, port, security, userName, AuthenticationMethod.Password, SecretId.New(), pinnedCertificate));

    /// <summary>收信與寄信都以 OAuth（XOAUTH2）登入的連線設定。</summary>
    public static AccountConnectionSettings OAuthSettings(string imapHost, int imapPort, string smtpHost, int smtpPort, string userName)
    {
        SecretId refreshToken = SecretId.New();
        return new AccountConnectionSettings(
            new ServerSettings(imapHost, imapPort, ConnectionSecurity.None, userName, AuthenticationMethod.OAuth2, refreshToken),
            new ServerSettings(smtpHost, smtpPort, ConnectionSecurity.None, userName, AuthenticationMethod.OAuth2, refreshToken),
            new OAuthClientRegistration(OAuthProvider.Google, "desktop-client.example", SecretId.New(), null));
    }

    public static ImapConnector Imap(IMailCredentialSource credentials, MailConnectionOptions? options = null, ProtocolLog? protocolLog = null) =>
        new(credentials, options ?? new MailConnectionOptions(), NullLoggerFactory.Instance, protocolLog);

    public static SmtpConnector Smtp(IMailCredentialSource credentials, MailConnectionOptions? options = null) =>
        new(credentials, options ?? new MailConnectionOptions(), NullLoggerFactory.Instance);

    /// <summary>不論設定中的主機是什麼，都連到 <paramref name="host"/>:<paramref name="port"/>（特例仍以設定中的主機判定）。</summary>
    public static MailConnectionOptions RedirectTo(string host, int port) =>
        new() { RedirectConnection = (_, _) => new DnsEndPoint(host, port) };

    /// <summary>透過代理以這個帳號的密碼連線並登入。</summary>
    public static Task<ImapSession> ConnectAsync(this ImapTestAccount account, FaultProxy proxy, CancellationToken cancellationToken, MailConnectionOptions? options = null) =>
        Imap(new TestCredentialSource(account.Password), options).ConnectAsync(PasswordSettings(proxy.Host, proxy.Port, account.UserName), cancellationToken);

    /// <summary>用戶端在登入之後送出的命令（不含登入命令本身）。</summary>
    public static IReadOnlyList<string> CommandsAfterLogin(this ProxyTranscript transcript, int connectionId) =>
        [.. transcript.ClientCommands(connectionId).SkipWhile(c => !c.StartsWith("AUTHENTICATE", StringComparison.Ordinal) && !c.StartsWith("LOGIN", StringComparison.Ordinal)).Skip(1)];
}
