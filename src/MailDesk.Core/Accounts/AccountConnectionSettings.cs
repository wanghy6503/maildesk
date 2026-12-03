namespace MailDesk.Core.Accounts;

/// <summary>連線的加密方式。</summary>
public enum ConnectionSecurity
{
    /// <summary>連線一建立就以 TLS 加密（例如 IMAP 的 993、SMTP 的 465）。</summary>
    SslOnConnect,

    /// <summary>以明文連線後用 STARTTLS 升級為加密連線；伺服器不支援時連線失敗，不退回明文。</summary>
    StartTls,

    /// <summary>不加密。只在使用者明確選擇時使用。</summary>
    None,
}

/// <summary>向伺服器證明身分的方式；決定機密參照指向的是密碼還是 OAuth 的 refresh token。</summary>
public enum AuthenticationMethod
{
    Password,

    OAuth2,
}

/// <summary>收信或寄信伺服器的連線設定。</summary>
/// <remarks>
/// 屬性只能經由建構式設定，所以任何實例都通過了驗證。
/// <see cref="ToString"/> 不輸出使用者名稱：它通常就是電子郵件位址。
/// </remarks>
public sealed record ServerSettings
{
    /// <summary>放行憑證的指紋長度：SHA-256 的 64 個小寫十六進位字元。</summary>
    private const int FingerprintLength = 64;

    /// <param name="host">主機名稱。</param>
    /// <param name="port">連接埠。</param>
    /// <param name="security">加密方式。</param>
    /// <param name="userName">登入的使用者名稱。</param>
    /// <param name="authentication">驗證方式。</param>
    /// <param name="secret">密碼或 refresh token 的參照。</param>
    /// <param name="pinnedCertificate">
    /// 使用者檢視後放行的伺服器憑證（leaf，DER 編碼）的 SHA-256，64 個小寫十六進位字元；沒有時為 <see langword="null"/>。
    /// 只在作業系統的憑證驗證失敗時用來比對，不加密的連線不能有。
    /// </param>
    /// <exception cref="ArgumentException">任何一個值不合法。</exception>
    public ServerSettings(
        string host,
        int port,
        ConnectionSecurity security,
        string userName,
        AuthenticationMethod authentication,
        SecretId secret,
        string? pinnedCertificate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (!Enum.IsDefined(security))
        {
            throw new ArgumentOutOfRangeException(nameof(security), "The connection security is not a defined value.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        if (!Enum.IsDefined(authentication))
        {
            throw new ArgumentOutOfRangeException(nameof(authentication), "The authentication method is not a defined value.");
        }

        if (secret == default)
        {
            throw new ArgumentException("The secret reference has not been initialised.", nameof(secret));
        }

        if (pinnedCertificate is not null)
        {
            if (pinnedCertificate.Length != FingerprintLength || !pinnedCertificate.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            {
                throw new ArgumentException("A pinned certificate is the SHA-256 of the certificate as 64 lowercase hexadecimal characters.", nameof(pinnedCertificate));
            }

            if (security == ConnectionSecurity.None)
            {
                throw new ArgumentException("An unencrypted connection has no certificate to pin.", nameof(pinnedCertificate));
            }
        }

        Host = host;
        Port = port;
        Security = security;
        UserName = userName;
        Authentication = authentication;
        Secret = secret;
        PinnedCertificate = pinnedCertificate;
    }

    public string Host { get; }

    public int Port { get; }

    public ConnectionSecurity Security { get; }

    public string UserName { get; }

    public AuthenticationMethod Authentication { get; }

    /// <summary>密碼或 refresh token 的參照；機密本身不在設定中。</summary>
    public SecretId Secret { get; }

    /// <summary>放行憑證的 SHA-256 指紋；沒有時為 <see langword="null"/>。</summary>
    public string? PinnedCertificate { get; }

    public override string ToString() =>
        $"{Host}:{Port.ToString(System.Globalization.CultureInfo.InvariantCulture)} {Security} {Authentication} secret {Secret}"
        + (PinnedCertificate is null ? string.Empty : " pinned certificate");
}

/// <summary>
/// 帳號的連線設定：收信（IMAP）與寄信（SMTP）伺服器，以及使用 OAuth 時的用戶端。其中沒有任何機密，只有機密的參照。
/// </summary>
public sealed record AccountConnectionSettings
{
    /// <param name="incoming">收信伺服器。</param>
    /// <param name="outgoing">寄信伺服器。</param>
    /// <param name="oAuthClient">任一伺服器以 OAuth 驗證時必須有，否則必須沒有。</param>
    /// <exception cref="ArgumentException">有伺服器以 OAuth 驗證卻沒有用戶端，或沒有任何伺服器以 OAuth 驗證卻有用戶端。</exception>
    public AccountConnectionSettings(ServerSettings incoming, ServerSettings outgoing, OAuthClientRegistration? oAuthClient = null)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);
        bool usesOAuth = incoming.Authentication == AuthenticationMethod.OAuth2 || outgoing.Authentication == AuthenticationMethod.OAuth2;
        if (usesOAuth != (oAuthClient is not null))
        {
            throw new ArgumentException(
                usesOAuth ? "A server that signs in with OAuth needs the account's OAuth client." : "Only accounts that sign in with OAuth have an OAuth client.",
                nameof(oAuthClient));
        }

        Incoming = incoming;
        Outgoing = outgoing;
        OAuthClient = oAuthClient;
    }

    public ServerSettings Incoming { get; }

    public ServerSettings Outgoing { get; }

    /// <summary>OAuth 的用戶端；只有以 OAuth 驗證的帳號有。</summary>
    public OAuthClientRegistration? OAuthClient { get; }

    /// <summary>設定參照的所有機密：收信與寄信的密碼或 refresh token（可以是同一個），以及 OAuth 用戶端的密鑰。</summary>
    public IReadOnlySet<SecretId> SecretReferences
    {
        get
        {
            var references = new HashSet<SecretId> { Incoming.Secret, Outgoing.Secret };
            if (OAuthClient?.ClientSecret is { } clientSecret)
            {
                references.Add(clientSecret);
            }

            return references;
        }
    }
}
