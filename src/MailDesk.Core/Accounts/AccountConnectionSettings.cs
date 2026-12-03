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
    /// <exception cref="ArgumentException">任何一個值不合法。</exception>
    public ServerSettings(string host, int port, ConnectionSecurity security, string userName, AuthenticationMethod authentication, SecretId secret)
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

        Host = host;
        Port = port;
        Security = security;
        UserName = userName;
        Authentication = authentication;
        Secret = secret;
    }

    public string Host { get; }

    public int Port { get; }

    public ConnectionSecurity Security { get; }

    public string UserName { get; }

    public AuthenticationMethod Authentication { get; }

    /// <summary>密碼或 refresh token 的參照；機密本身不在設定中。</summary>
    public SecretId Secret { get; }

    public override string ToString() =>
        $"{Host}:{Port.ToString(System.Globalization.CultureInfo.InvariantCulture)} {Security} {Authentication} secret {Secret}";
}

/// <summary>
/// 帳號的連線設定：收信（IMAP）與寄信（SMTP）伺服器。其中沒有任何機密，只有機密的參照。
/// </summary>
public sealed record AccountConnectionSettings
{
    public AccountConnectionSettings(ServerSettings incoming, ServerSettings outgoing)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);
        Incoming = incoming;
        Outgoing = outgoing;
    }

    public ServerSettings Incoming { get; }

    public ServerSettings Outgoing { get; }

    /// <summary>設定參照的所有機密；收信與寄信可以共用同一個機密。</summary>
    public IReadOnlySet<SecretId> SecretReferences => new HashSet<SecretId> { Incoming.Secret, Outgoing.Secret };
}
