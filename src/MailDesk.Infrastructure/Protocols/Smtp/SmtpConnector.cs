using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols.Smtp;

/// <summary>
/// 建立已驗證的 SMTP 連線：連線、TLS 驗證（與 IMAP 相同的放行規則）、EHLO（名稱固定為 <c>[127.0.0.1]</c>，不送出電腦名稱）、
/// 以密碼或 XOAUTH2 驗證。只做到登入為止：登入檢查以它確認可以登入，寄送沿用這個連線建立。
/// </summary>
public sealed partial class SmtpConnector
{
    /// <summary>EHLO 送出的名稱；MailKit 把位址寫成 <c>[127.0.0.1]</c>，所以伺服器看到的是 <c>EHLO [127.0.0.1]</c>，不含電腦名稱。</summary>
    public const string LocalDomain = "127.0.0.1";

    private readonly IMailCredentialSource _credentials;
    private readonly MailConnectionOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly ProtocolLog? _protocolLog;

    /// <param name="credentials">取得與交回憑證。</param>
    /// <param name="options">期限與測試用的設定。</param>
    /// <param name="loggerFactory">日誌。</param>
    /// <param name="protocolLog">協定紀錄；沒有時不記錄（預設）。</param>
    public SmtpConnector(IMailCredentialSource credentials, MailConnectionOptions options, ILoggerFactory loggerFactory, ProtocolLog? protocolLog = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _credentials = credentials;
        _options = options;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<SmtpConnector>();
        _protocolLog = protocolLog;
    }

    /// <summary>連線到 <paramref name="settings"/> 的寄信伺服器並完成驗證。不送出 MAIL、RCPT、DATA。</summary>
    /// <param name="settings">帳號的連線設定；使用其中的寄信伺服器。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>已驗證的連線；用完以 <see cref="SmtpSession.DisconnectAsync"/> 結束。</returns>
    /// <exception cref="MailErrorException">
    /// 無法建立：無法連線或逾時；憑證不受信任（附有 <see cref="ServerCertificateInfo"/>）；伺服器拒絕憑證
    /// （<see cref="MailErrorReason.CredentialRejected"/>，被拒的憑證已交回 <see cref="IMailCredentialSource.Reject"/>）等。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<SmtpSession> ConnectAsync(AccountConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ServerSettings server = settings.Outgoing;
        SmtpClient client = _protocolLog is null ? new SmtpClient() : new SmtpClient(_protocolLog.CreateConnection("smtp"));
        client.LocalDomain = LocalDomain;
        var certificates = new CertificateCheck(server.PinnedCertificate);
        client.ServerCertificateValidationCallback = certificates.Validate;
        try
        {
            try
            {
                await MailServiceConnection.ConnectAsync(client, server, _options, cancellationToken);
            }
            catch (Exception ex) when (IsFailure(ex, cancellationToken))
            {
                throw Failed(SmtpErrorClassifier.Classify(ex, SmtpOperation.Connect, certificates.Rejected), SmtpOperation.Connect, ex);
            }

            MailCredential credential = await _credentials.GetAsync(settings, MailService.Outgoing, cancellationToken);
            try
            {
                switch (credential)
                {
                    case PasswordCredential password:
                        await client.AuthenticateAsync(password.UserName, password.Password, cancellationToken);
                        break;
                    case AccessTokenCredential token:
                        await client.AuthenticateAsync(new SaslMechanismOAuth2(token.UserName, token.AccessToken), cancellationToken);
                        break;
                    default:
                        throw new InvalidOperationException("The credential source returned an unknown kind of credential.");
                }
            }
            catch (Exception ex) when (IsFailure(ex, cancellationToken))
            {
                MailError error = SmtpErrorClassifier.Classify(ex, SmtpOperation.Authenticate);
                if (error.Reason == MailErrorReason.CredentialRejected)
                {
                    _credentials.Reject(settings, MailService.Outgoing, credential);
                }

                throw Failed(error, SmtpOperation.Authenticate, ex);
            }

            return new SmtpSession(client, _loggerFactory.CreateLogger<SmtpSession>());
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool IsFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException
            ? !cancellationToken.IsCancellationRequested
            : ImapSession.IsProtocolFailure(exception) || exception is NotSupportedException;

    private MailErrorException Failed(MailError error, SmtpOperation operation, Exception exception)
    {
        ConnectFailed(_logger, operation, error.Category, error.Reason, error.Diagnostic);
        return new MailErrorException(error, exception);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMTP connection failed at {Operation}: {Category}/{Reason} ({Diagnostic})")]
    private static partial void ConnectFailed(ILogger logger, SmtpOperation operation, MailErrorCategory category, MailErrorReason reason, string? diagnostic);
}
