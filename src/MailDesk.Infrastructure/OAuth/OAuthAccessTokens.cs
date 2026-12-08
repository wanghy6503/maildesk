using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 以帳號的連線設定取得某一種範圍的 access token（通訊錄的供應者與 Google 行事曆使用）。refresh token 與用戶端取自收信伺服器的設定，
/// 與郵件共用同一個 refresh token；權杖依範圍的種類分別快取。
/// </summary>
public interface IOAuthAccessTokens
{
    /// <summary>取得 <paramref name="kind"/> 的 access token。</summary>
    /// <exception cref="MailErrorException">
    /// 帳號不是 OAuth 帳號（<see cref="MailErrorReason.ClientRegistrationInvalid"/>）、範圍沒有授予（<see cref="MailErrorReason.ScopeNotGranted"/>），
    /// 或刷新失敗（授權失效、機密無法使用、無法連線、伺服器暫時無法服務等）。
    /// </exception>
    ValueTask<OAuthAccessToken> GetAsync(AccountConnectionSettings connection, OAuthScopeKind kind, CancellationToken cancellationToken);

    /// <summary>伺服器拒絕了 <paramref name="accessToken"/>：快取中仍是它時丟棄，下一次取得時刷新。</summary>
    void Reject(AccountConnectionSettings connection, string accessToken);
}

/// <summary><see cref="IOAuthAccessTokens"/> 的實作：委派給程序中唯一的 <see cref="OAuthTokenManager"/>。</summary>
public sealed class OAuthAccessTokens : IOAuthAccessTokens
{
    private readonly OAuthTokenManager _tokens;

    public OAuthAccessTokens(OAuthTokenManager tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        _tokens = tokens;
    }

    public ValueTask<OAuthAccessToken> GetAsync(AccountConnectionSettings connection, OAuthScopeKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Incoming.Authentication != AuthenticationMethod.OAuth2 || connection.OAuthClient is not { } client)
        {
            throw new MailErrorException(new MailError(MailErrorReason.ClientRegistrationInvalid, "not-oauth"));
        }

        return _tokens.GetAccessTokenAsync(client, connection.Incoming.Secret, kind, cancellationToken);
    }

    public void Reject(AccountConnectionSettings connection, string accessToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Incoming.Authentication == AuthenticationMethod.OAuth2)
        {
            _tokens.Reject(connection.Incoming.Secret, accessToken);
        }
    }
}
