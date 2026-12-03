namespace MailDesk.Core.Accounts;

/// <summary>OAuth 的供應者。端點、範圍與轉址位址的形式由各供應者的描述決定。</summary>
public enum OAuthProvider
{
    Google,

    Microsoft,
}

/// <summary>
/// 帳號使用的 OAuth 用戶端。refresh token 綁定發給它的用戶端，所以每個帳號在連線設定中保存自己的一份：
/// 使用者之後重新匯入另一個用戶端，既有帳號仍以原本的用戶端刷新權杖。
/// </summary>
/// <remarks>
/// Google 的桌面用戶端在權杖請求中必須附上用戶端密鑰（安裝在使用者電腦上的程式無法真正保密，但仍以機密保存）；
/// Microsoft 的公開用戶端沒有密鑰，可以指定租用戶。
/// <see cref="ToString"/> 不輸出用戶端識別碼：它屬於使用者自己的應用程式註冊。
/// </remarks>
public sealed record OAuthClientRegistration
{
    /// <param name="provider">供應者。</param>
    /// <param name="clientId">用戶端識別碼。</param>
    /// <param name="clientSecret">用戶端密鑰的機密參照；Google 必須有，Microsoft 必須沒有。</param>
    /// <param name="tenant">Microsoft 的租用戶（GUID 或網域名稱，或 <c>common</c>、<c>organizations</c>、<c>consumers</c>）；沒有時使用 <c>common</c>。Google 必須沒有。</param>
    /// <exception cref="ArgumentException">任何一個值不合法，或與供應者不相符。</exception>
    public OAuthClientRegistration(OAuthProvider provider, string clientId, SecretId? clientSecret, string? tenant)
    {
        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(provider), "The OAuth provider is not a defined value.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (clientSecret == default(SecretId))
        {
            throw new ArgumentException("The client secret reference has not been initialised.", nameof(clientSecret));
        }

        switch (provider)
        {
            case OAuthProvider.Google when clientSecret is null:
                throw new ArgumentException("A Google desktop client needs its client secret.", nameof(clientSecret));
            case OAuthProvider.Google when tenant is not null:
                throw new ArgumentException("Only Microsoft clients have a tenant.", nameof(tenant));
            case OAuthProvider.Microsoft when clientSecret is not null:
                throw new ArgumentException("A Microsoft public client has no client secret.", nameof(clientSecret));
            case OAuthProvider.Microsoft when tenant is not null && !IsTenant(tenant):
                // 租用戶會成為端點網址的一段路徑，只接受 GUID 與網域名稱會用到的字元
                throw new ArgumentException("The tenant must be a GUID or a domain name.", nameof(tenant));
            default:
                break;
        }

        Provider = provider;
        ClientId = clientId;
        ClientSecret = clientSecret;
        Tenant = tenant;
    }

    public OAuthProvider Provider { get; }

    public string ClientId { get; }

    /// <summary>用戶端密鑰的機密參照；只有 Google 有。</summary>
    public SecretId? ClientSecret { get; }

    /// <summary>Microsoft 的租用戶；沒有時使用 <c>common</c>。</summary>
    public string? Tenant { get; }

    public override string ToString() =>
        Tenant is null ? $"{Provider} client" : $"{Provider} client for tenant {Tenant}";

    private static bool IsTenant(string tenant) =>
        tenant.Length is > 0 and <= 255 && tenant.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
}
