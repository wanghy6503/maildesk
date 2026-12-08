using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 漸進同意（<see cref="IOAuthScopeConsent"/>）：在系統瀏覽器以登入時的範圍、已授予的範圍與新的範圍要求授權，
/// 核對登入的位址、郵件的範圍與新的範圍都授予之後，才以新的 refresh token 取代帳號的 refresh token 並保存已授予的範圍。
/// </summary>
/// <remarks>
/// <para>
/// 桌面應用程式的授權請求不會自動包含先前授予的範圍，所以授權請求明確列出全部範圍；新的 refresh token 因此涵蓋郵件與所有已授予的種類，
/// 取代原本的 refresh token 不會讓郵件或另一種同步失去權限。郵件的範圍沒有授予時（使用者在同意畫面取消勾選）不取代，郵件才不會因此中斷。
/// </para>
/// <para>
/// 每個權杖請求只能針對一個資源的供應者（Microsoft）以郵件的範圍交換授權碼（取得 id_token 與 refresh token），
/// 再以新的 refresh token 刷新新範圍的權杖，確認它確實授予。
/// </para>
/// <para>取消、逾時、拒絕與任何檢查失敗都不改變帳號的機密與設定。</para>
/// </remarks>
public sealed partial class OAuthScopeConsent : IOAuthScopeConsent
{
    private readonly OAuthAuthorizer _authorizer;
    private readonly OAuthTokenManager _tokens;
    private readonly ISecretStore _secrets;
    private readonly IAccountSettingsStore _settings;
    private readonly IStorageReader _reader;
    private readonly IOAuthScopeGrants _grants;
    private readonly ILogger _logger;

    public OAuthScopeConsent(
        OAuthAuthorizer authorizer,
        OAuthTokenManager tokens,
        ISecretStore secrets,
        IAccountSettingsStore settings,
        IStorageReader reader,
        IOAuthScopeGrants grants,
        ILogger<OAuthScopeConsent> logger)
    {
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(logger);
        _authorizer = authorizer;
        _tokens = tokens;
        _secrets = secrets;
        _settings = settings;
        _reader = reader;
        _grants = grants;
        _logger = logger;
    }

    public async Task<OAuthScopeStatus> GetStatusAsync(AccountId account, OAuthScopeKind kind, CancellationToken cancellationToken = default)
    {
        if (await ConnectionAsync(account, cancellationToken).ConfigureAwait(false) is not { OAuthClient: { } client })
        {
            return OAuthScopeStatus.NotApplicable;
        }

        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        if (!descriptor.Supports(kind))
        {
            return OAuthScopeStatus.NotSupported;
        }

        return kind == OAuthScopeKind.Mail || await IsGrantedAsync(account, descriptor, kind, cancellationToken).ConfigureAwait(false)
            ? OAuthScopeStatus.Granted
            : OAuthScopeStatus.NotGranted;
    }

    public async Task<OAuthConsentResult> RequestAsync(
        AccountId account,
        OAuthScopeKind kind,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default)
    {
        AccountConnectionSettings? connection = await ConnectionAsync(account, cancellationToken).ConfigureAwait(false);
        string? address = await AddressAsync(account, cancellationToken).ConfigureAwait(false);
        if (kind == OAuthScopeKind.Mail || connection is not { OAuthClient: { } client } || address is null
            || !OAuthProviderDescriptor.For(client.Provider).Supports(kind))
        {
            return Finish(account, kind, OAuthConsentResult.Of(OAuthConsentOutcome.NotSupported));
        }

        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        var kinds = new List<OAuthScopeKind> { kind };
        foreach (OAuthScopeKind other in Enum.GetValues<OAuthScopeKind>().Where(other => other != OAuthScopeKind.Mail && other != kind && descriptor.Supports(other)))
        {
            if (await IsGrantedAsync(account, descriptor, other, cancellationToken).ConfigureAwait(false))
            {
                kinds.Add(other);
            }
        }

        string? exchangeScope = descriptor.SendsScopeInTokenRequests ? descriptor.ScopeParameter : null;
        OAuthAuthorizer.Flow flow = await _authorizer.AuthorizeAsync(client, descriptor.ConsentScopeParameter(kinds), exchangeScope, authorizationStarted, cancellationToken).ConfigureAwait(false);
        if (flow.Early is { } early)
        {
            return Finish(account, kind, early.Outcome switch
            {
                OAuthSignInOutcome.Cancelled => OAuthConsentResult.Of(OAuthConsentOutcome.Cancelled),
                OAuthSignInOutcome.TimedOut => OAuthConsentResult.Of(OAuthConsentOutcome.TimedOut),
                _ => OAuthConsentResult.Failed(early.Error ?? new MailError(MailErrorReason.UnexpectedResponse, "consent")),
            });
        }

        OAuthTokenResponse response = flow.Response!;
        if (response.RefreshToken is not { } refreshToken)
        {
            return Finish(account, kind, OAuthConsentResult.Failed(new MailError(MailErrorReason.ScopeNotGranted, "no-refresh-token")));
        }

        if (OAuthProtocol.ReadAddress(response.IdToken, descriptor.AddressClaims) is not { } signedIn)
        {
            return Finish(account, kind, OAuthConsentResult.Failed(new MailError(MailErrorReason.UnexpectedResponse, "id_token-address")));
        }

        if (!string.Equals(signedIn, address.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Finish(account, kind, OAuthConsentResult.WrongAccount(signedIn));
        }

        if (!OAuthProtocol.GrantsAll(response.Scope, descriptor.MailScopes))
        {
            return Finish(account, kind, OAuthConsentResult.Failed(new MailError(MailErrorReason.ScopeNotGranted, "mail-scope")));
        }

        // 交換的權杖屬於郵件的資源時，以新的 refresh token 刷新新範圍的權杖來確認授予；否則交換的回應列出全部授予的範圍
        OAuthAccessToken scoped;
        if (exchangeScope is null)
        {
            if (!OAuthProtocol.GrantsAll(response.Scope, descriptor.ScopesFor(kind)))
            {
                return Finish(account, kind, OAuthConsentResult.Failed(new MailError(MailErrorReason.ScopeNotGranted, $"scope-missing; kind={kind}")));
            }

            scoped = new OAuthAccessToken(response.AccessToken, flow.RequestedAt + (response.ExpiresIn ?? OAuthTokenManager.DefaultLifetime));
        }
        else
        {
            DateTimeOffset requestedAt = flow.RequestedAt;
            try
            {
                OAuthTokenResponse check = await _tokens.RefreshWithAsync(client, refreshToken, kind, cancellationToken).ConfigureAwait(false);
                scoped = new OAuthAccessToken(check.AccessToken, requestedAt + (check.ExpiresIn ?? OAuthTokenManager.DefaultLifetime));
                refreshToken = check.RefreshToken ?? refreshToken;
            }
            catch (MailErrorException exception)
            {
                return Finish(account, kind, OAuthConsentResult.Failed(exception.Error));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Finish(account, kind, OAuthConsentResult.Of(OAuthConsentOutcome.Cancelled));
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Finish(account, kind, OAuthConsentResult.Of(OAuthConsentOutcome.Cancelled));
        }

        // 與重新授權相同：以新的值取代原本的 refresh token 機密，丟掉以它為鍵的快取，再放入這次取得的權杖
        SecretId secret = connection.Incoming.Secret;
        _secrets.Replace(secret, refreshToken);
        _tokens.Forget(secret);
        _tokens.Store(secret, kind, scoped);

        // 交換得到的權杖涵蓋郵件的範圍（以郵件的範圍交換，或回應涵蓋全部範圍）
        _tokens.Store(secret, OAuthScopeKind.Mail, new OAuthAccessToken(response.AccessToken, flow.RequestedAt + (response.ExpiresIn ?? OAuthTokenManager.DefaultLifetime)));

        await _grants.SaveAsync(account, kind, descriptor.ScopesFor(kind), CancellationToken.None).ConfigureAwait(false);

        // 同意畫面可以只勾選部分範圍：回應列出授予的範圍時，先前授予而這次沒有勾選的種類改為未授予
        if (response.Scope is not null && exchangeScope is null)
        {
            foreach (OAuthScopeKind other in kinds.Where(other => other != kind && !OAuthProtocol.GrantsAll(response.Scope, descriptor.ScopesFor(other))))
            {
                await _grants.SaveAsync(account, other, [], CancellationToken.None).ConfigureAwait(false);
            }
        }

        return Finish(account, kind, OAuthConsentResult.Success());
    }

    private async Task<bool> IsGrantedAsync(AccountId account, OAuthProviderDescriptor descriptor, OAuthScopeKind kind, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> granted = await _grants.ReadAsync(account, kind, cancellationToken).ConfigureAwait(false);
        return granted.Count > 0 && OAuthProtocol.GrantsAll(string.Join(' ', granted), descriptor.ScopesFor(kind));
    }

    /// <summary>以 OAuth 登入的帳號的連線設定；帳號不存在、設定無法使用或不是 OAuth 帳號時為 <see langword="null"/>。</summary>
    private async Task<AccountConnectionSettings?> ConnectionAsync(AccountId account, CancellationToken cancellationToken)
    {
        AccountSettingsReadResult read = await _settings.ReadAsync(account, cancellationToken).ConfigureAwait(false);
        return read.IsLoaded && read.Settings.Incoming.Authentication == AuthenticationMethod.OAuth2 && read.Settings.OAuthClient is not null ? read.Settings : null;
    }

    private Task<string?> AddressAsync(AccountId account, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<string?>("SELECT address FROM account WHERE id = @Id", new { Id = account.Value }, transaction),
            cancellationToken);

    private OAuthConsentResult Finish(AccountId account, OAuthScopeKind kind, OAuthConsentResult result)
    {
        ConsentFinished(_logger, account.Value, kind, result.Outcome, result.Error?.Reason, result.Error?.Diagnostic ?? "-");
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth consent for account {AccountId} ({Kind}) finished: {Outcome} {Reason} ({Diagnostic})")]
    private static partial void ConsentFinished(ILogger logger, long accountId, OAuthScopeKind kind, OAuthConsentOutcome outcome, MailErrorReason? reason, string diagnostic);
}
