using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MailService = MailDesk.Core.Accounts.MailService;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>
/// 建立已驗證的 IMAP 連線：連線與 TLS 驗證（作業系統驗證失敗時只接受使用者放行的憑證）、以 <see cref="IMailCredentialSource"/>
/// 取得的密碼或 access token（XOAUTH2）驗證、依伺服器特例送出 ID、伺服器有 QRESYNC 時 <c>ENABLE QRESYNC</c>，最後產生
/// <see cref="ServerCapabilities"/>。同步執行者的命令連線、IDLE 連線、下載連線與登入檢查都經由這裡建立。
/// </summary>
public sealed partial class ImapConnector
{
    private static readonly string ClientVersion = ReadClientVersion();

    private readonly IMailCredentialSource _credentials;
    private readonly MailConnectionOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly ProtocolLog? _protocolLog;

    /// <param name="credentials">取得與交回憑證。</param>
    /// <param name="options">期限與測試用的設定。</param>
    /// <param name="loggerFactory">日誌。</param>
    /// <param name="protocolLog">協定紀錄；沒有時不記錄（預設）。</param>
    public ImapConnector(IMailCredentialSource credentials, MailConnectionOptions options, ILoggerFactory loggerFactory, ProtocolLog? protocolLog = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _credentials = credentials;
        _options = options;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ImapConnector>();
        _protocolLog = protocolLog;
    }

    /// <summary>連線到 <paramref name="settings"/> 的收信伺服器並完成驗證與準備。</summary>
    /// <param name="settings">帳號的連線設定；使用其中的收信伺服器。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>可以使用的連線；用完以 <see cref="ImapSession.DisposeAsync"/> 登出並釋放。</returns>
    /// <exception cref="MailErrorException">
    /// 無法建立：無法連線或逾時（網路類）；憑證不受信任（<see cref="MailErrorReason.CertificateUntrusted"/>，
    /// 錯誤附有 <see cref="ServerCertificateInfo"/> 供使用者檢視後放行）；伺服器拒絕憑證（<see cref="MailErrorReason.CredentialRejected"/>，
    /// 被拒的憑證已交回 <see cref="IMailCredentialSource.Reject"/>，是否重試由呼叫端決定）；無法取得憑證（原因來自憑證來源）等。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ServerSettings server = settings.Incoming;
        long started = Stopwatch.GetTimestamp();
        var observer = new ImapWireObserver(_protocolLog?.CreateConnection("imap"));
        var client = new ImapClient(observer);
        var certificates = new CertificateCheck(server.PinnedCertificate);
        client.ServerCertificateValidationCallback = certificates.Validate;
        try
        {
            await Step(ImapOperation.Connect, () => MailServiceConnection.ConnectAsync(client, server, _options, cancellationToken), observer, certificates, cancellationToken);
            ServerQuirks quirks = ServerQuirks.Detect(server.Host, observer.Greeting);
            await AuthenticateAsync(client, observer, settings, cancellationToken);

            bool quickResync = false;
            await Step(
                ImapOperation.Prepare,
                async () =>
                {
                    if (quirks.SendClientId)
                    {
                        await IdentifyAsync(client, cancellationToken);
                    }

                    if (client.Capabilities.Contains(ImapCapability.QuickResync) && !quirks.DisableQuickResync)
                    {
                        await client.EnableAsync(ImapFeatures.QuickResync, cancellationToken);
                        quickResync = true;
                    }
                },
                observer,
                certificates,
                cancellationToken);

            ServerCapabilities capabilities = Capabilities(client.Capabilities, quickResync);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Connected(_logger, server.Security, capabilities.CondStore, capabilities.QResync, capabilities.Idle, capabilities.GmailExtensions, elapsed);
            return new ImapSession(client, observer, capabilities, quirks, _options, _loggerFactory.CreateLogger<ImapSession>());
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>由伺服器宣告的能力產生同步使用的能力。</summary>
    /// <param name="capabilities">驗證之後的能力集合。</param>
    /// <param name="quickResync">這條連線已啟用 QRESYNC。</param>
    internal static ServerCapabilities Capabilities(ImapCapabilities capabilities, bool quickResync)
    {
        uint? messageLimit = null;
        foreach (string value in capabilities.GetValues("MESSAGELIMIT"))
        {
            if (uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint limit) && limit > 0)
            {
                messageLimit = messageLimit is { } current ? Math.Min(current, limit) : limit;
            }
        }

        return new ServerCapabilities
        {
            CondStore = quickResync || capabilities.Contains(ImapCapability.CondStore),
            QResync = quickResync,
            ESearch = capabilities.Contains(ImapCapability.ESearch),
            Idle = capabilities.Contains(ImapCapability.Idle),
            ListStatus = capabilities.Contains(ImapCapability.ListStatus),
            Preview = capabilities.Contains(ImapCapability.Preview),
            GmailExtensions = capabilities.Contains(ImapCapability.GMailExt1),
            Move = capabilities.Contains(ImapCapability.Move),
            UidPlus = capabilities.Contains(ImapCapability.UidPlus),
            MessageLimit = messageLimit,
        };
    }

    private async Task AuthenticateAsync(ImapClient client, ImapWireObserver observer, AccountConnectionSettings settings, CancellationToken cancellationToken)
    {
        MailCredential credential = await _credentials.GetAsync(settings, MailService.Incoming, cancellationToken);
        observer.BeginCommand();
        try
        {
            switch (credential)
            {
                case PasswordCredential password:
                    await client.AuthenticateAsync(password.UserName, password.Password, cancellationToken);
                    break;
                case AccessTokenCredential token:
                    // OAUTHBEARER 的實作送出 port=-1，Gmail 與 Microsoft 都改用 XOAUTH2
                    await client.AuthenticateAsync(new SaslMechanismOAuth2(token.UserName, token.AccessToken), cancellationToken);
                    break;
                default:
                    throw new InvalidOperationException("The credential source returned an unknown kind of credential.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ImapSession.IsProtocolFailure(ex) || ex is NotSupportedException || ex is OperationCanceledException)
        {
            // 驗證成功之後 MailKit 會自動列出命名空間與特殊用途資料夾；那些命令的失敗不是驗證失敗
            ImapOperation operation = client.IsAuthenticated ? ImapOperation.List : ImapOperation.Authenticate;
            MailError error = ImapErrorClassifier.Classify(ex, operation, observer.FailureCodes());
            if (error.Reason == MailErrorReason.CredentialRejected)
            {
                _credentials.Reject(settings, MailService.Incoming, credential);
            }

            ConnectFailed(_logger, operation, error.Category, error.Reason, error.Diagnostic);
            throw new MailErrorException(error, ex);
        }
    }

    private async Task IdentifyAsync(ImapClient client, CancellationToken cancellationToken)
    {
        // MailKit 只在伺服器宣告 ID 時送出；沒有宣告的伺服器即使需要也無法以 MailKit 送出
        if (!client.Capabilities.Contains(ImapCapability.Id))
        {
            ClientIdUnavailable(_logger);
            return;
        }

        await client.IdentifyAsync(new ImapImplementation { Name = "MailDesk", Version = ClientVersion }, cancellationToken);
    }

    /// <summary>執行連線建立的一個步驟，把失敗轉成 <see cref="MailErrorException"/>。</summary>
    private async Task Step(ImapOperation operation, Func<Task> action, ImapWireObserver observer, CertificateCheck certificates, CancellationToken cancellationToken)
    {
        observer.BeginCommand();
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ImapSession.IsProtocolFailure(ex) || ex is NotSupportedException || ex is OperationCanceledException)
        {
            MailError error = ex is MailErrorException mail
                ? mail.Error
                : ImapErrorClassifier.Classify(ex, operation, observer.FailureCodes(), certificates.Rejected);
            ConnectFailed(_logger, operation, error.Category, error.Reason, error.Diagnostic);
            throw ex as MailErrorException ?? new MailErrorException(error, ex);
        }
    }

    private static string ReadClientVersion()
    {
        string? version = typeof(ImapConnector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(version))
        {
            return "0";
        }

        // 去掉建置中繼資料（例如 +commit），只送出版本號
        int metadata = version.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "IMAP connected ({Security}): CONDSTORE {CondStore}, QRESYNC {QResync}, IDLE {Idle}, labels {Labels} in {ElapsedMilliseconds:0} ms")]
    private static partial void Connected(ILogger logger, ConnectionSecurity security, bool condStore, bool qResync, bool idle, bool labels, double elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "IMAP connection failed at {Operation}: {Category}/{Reason} ({Diagnostic})")]
    private static partial void ConnectFailed(ILogger logger, ImapOperation operation, MailErrorCategory category, MailErrorReason reason, string? diagnostic);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The server needs an ID command but does not advertise ID; folders may fail to open")]
    private static partial void ClientIdUnavailable(ILogger logger);
}
