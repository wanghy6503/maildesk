using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// Google 行事曆（CalDAV）的 access token：帳號已授予行事曆的範圍時，以帳號的 refresh token 取得行事曆範圍的權杖（與郵件的權杖分別快取）。
/// </summary>
/// <remarks>
/// 沒有授予（設定中沒有、或伺服器表示沒有同意）時傳回 <see langword="null"/>，行事曆同步據此要求使用者同意。
/// 其他取得權杖的失敗轉成 DAV 的失敗：網路與伺服器的暫時錯誤退避重試，授權失效與機密無法使用依帳密被拒的規則，用戶端與政策的問題需要處理。
/// </remarks>
public sealed class CalendarAccessTokens : ICalendarAccessTokens
{
    private readonly IAccountSettingsStore _settings;
    private readonly IOAuthAccessTokens _tokens;
    private readonly IOAuthScopeGrants _grants;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, AccountConnectionSettings> _connections = [];

    public CalendarAccessTokens(IAccountSettingsStore settings, IOAuthAccessTokens tokens, IOAuthScopeGrants grants)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(grants);
        _settings = settings;
        _tokens = tokens;
        _grants = grants;
    }

    public async ValueTask<string?> GetAsync(AccountId account, CancellationToken cancellationToken)
    {
        AccountSettingsReadResult read = await _settings.ReadAsync(account, cancellationToken).ConfigureAwait(false);
        if (!read.IsLoaded || read.Settings.OAuthClient is not { } client || read.Settings.Incoming.Authentication != AuthenticationMethod.OAuth2)
        {
            return null;
        }

        IReadOnlyList<string> granted = await _grants.ReadAsync(account, OAuthScopeKind.Calendar, cancellationToken).ConfigureAwait(false);
        if (granted.Count == 0 || !OAuthProtocol.GrantsAll(string.Join(' ', granted), OAuthProviderDescriptor.For(client.Provider).ScopesFor(OAuthScopeKind.Calendar)))
        {
            return null;
        }

        lock (_gate)
        {
            _connections[account.Value] = read.Settings;
        }

        try
        {
            return (await _tokens.GetAsync(read.Settings, OAuthScopeKind.Calendar, cancellationToken).ConfigureAwait(false)).Value;
        }
        catch (MailErrorException ex) when (ex.Error.Reason == MailErrorReason.ScopeNotGranted)
        {
            return null;
        }
        catch (MailErrorException ex)
        {
            throw new DavException(Failure(ex.Error.Reason), ex.Error, ex);
        }
    }

    public void Reject(AccountId account, string accessToken)
    {
        AccountConnectionSettings? connection;
        lock (_gate)
        {
            connection = _connections.GetValueOrDefault(account.Value);
        }

        if (connection is not null)
        {
            _tokens.Reject(connection, accessToken);
        }
    }

    private static DavFailure Failure(MailErrorReason reason) => reason switch
    {
        MailErrorReason.Unreachable or MailErrorReason.ConnectionLost or MailErrorReason.TimedOut => DavFailure.Network,
        MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections or MailErrorReason.ServerFailure => DavFailure.ServerUnavailable,
        MailErrorReason.AuthorizationRevoked or MailErrorReason.SecretUndecryptable or MailErrorReason.SecretMissing or MailErrorReason.CredentialRejected => DavFailure.CredentialRejected,
        MailErrorReason.ClientRegistrationInvalid or MailErrorReason.AccessBlocked or MailErrorReason.AuthorizationDenied => DavFailure.Forbidden,
        _ => DavFailure.InvalidResponse,
    };
}
