namespace MailDesk.Core.Accounts.Providers;

/// <summary>登入伺服器時使用者名稱的形式。</summary>
public enum UserNameForm
{
    /// <summary>完整的電子郵件位址，例如 <c>someone@example.com</c>。</summary>
    FullAddress,

    /// <summary>位址中 @ 之前的部分，例如 <c>someone</c>。</summary>
    LocalPart,
}

/// <summary>伺服器的預設主機、連接埠與加密方式。</summary>
/// <remarks>描述中的伺服器一定加密：不加密只能由使用者在設定時明確選擇，描述與建議都不會提出。</remarks>
public sealed record ServerEndpoint
{
    /// <param name="host">主機名稱，小寫 ASCII。</param>
    /// <param name="port">連接埠。</param>
    /// <param name="security">加密方式；不能是 <see cref="ConnectionSecurity.None"/>。</param>
    /// <exception cref="ArgumentException">任何一個值不合法，或加密方式是不加密。</exception>
    public ServerEndpoint(string host, int port, ConnectionSecurity security)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (security is not (ConnectionSecurity.SslOnConnect or ConnectionSecurity.StartTls))
        {
            throw new ArgumentOutOfRangeException(nameof(security), "A suggested server is always encrypted.");
        }

        Host = host;
        Port = port;
        Security = security;
    }

    public string Host { get; }

    public int Port { get; }

    public ConnectionSecurity Security { get; }
}

/// <summary>
/// 一個郵件供應者的描述：新增帳號時用來自動帶入伺服器設定的本機資料。內建的描述在 <see cref="MailProviders"/>。
/// </summary>
/// <remarks>
/// <para>
/// 描述只是已知的預設值，帳號實際使用的設定必須通過登入檢查才會被保存。
/// 能力（是否使用標籤、IDLE 等）由伺服器宣告，不由描述推測；OAuth 的端點、範圍與轉址位址屬於 OAuth 的描述，這裡只以
/// <see cref="OAuthProvider"/> 指出以哪一個 OAuth 供應者登入。
/// </para>
/// <para>
/// 設定說明的資源鍵固定是 <c>ProviderSetupHelp_</c> 加上 <see cref="Id"/>（例如 <c>ProviderSetupHelp_yahoo</c>），
/// 文字由介面的資源檔提供；新增描述時要在資源檔加入同名的項目。
/// </para>
/// </remarks>
public sealed class MailProviderDescriptor
{
    private const string SetupHelpResourceKeyPrefix = "ProviderSetupHelp_";

    /// <param name="id">穩定的識別：小寫 ASCII 字母與數字。會寫入設定與日誌，發布後不能改變。</param>
    /// <param name="displayName">顯示名稱：品牌名稱，不翻譯。</param>
    /// <param name="authentication">驗證方式。</param>
    /// <param name="oAuthProvider">以 OAuth 驗證時登入的 OAuth 供應者；以密碼驗證時必須是 <see langword="null"/>。</param>
    /// <param name="requiresAppPassword">密碼是否必須是供應者產生的應用程式密碼；只有以密碼驗證時可以是 <see langword="true"/>。</param>
    /// <param name="incoming">收信（IMAP）伺服器的預設。</param>
    /// <param name="outgoing">寄信（SMTP）伺服器的預設。</param>
    /// <param name="userNameForm">使用者名稱的形式。</param>
    /// <param name="domains">所屬的電子郵件網域：至少一個，小寫 ASCII（國際化網域以 ASCII 形式），不重複。</param>
    /// <exception cref="ArgumentException">任何一個值不合法，或驗證方式與 OAuth 供應者、應用程式密碼不相符。</exception>
    public MailProviderDescriptor(
        string id,
        string displayName,
        AuthenticationMethod authentication,
        OAuthProvider? oAuthProvider,
        bool requiresAppPassword,
        ServerEndpoint incoming,
        ServerEndpoint outgoing,
        UserNameForm userNameForm,
        IEnumerable<string> domains)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)))
        {
            throw new ArgumentException("A provider identifier consists of lowercase ASCII letters and digits.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (!Enum.IsDefined(authentication))
        {
            throw new ArgumentOutOfRangeException(nameof(authentication), "The authentication method is not a defined value.");
        }

        if ((authentication == AuthenticationMethod.OAuth2) != (oAuthProvider is not null))
        {
            throw new ArgumentException("A provider names its OAuth provider exactly when it signs in with OAuth.", nameof(oAuthProvider));
        }

        if (oAuthProvider is { } provider && !Enum.IsDefined(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(oAuthProvider), "The OAuth provider is not a defined value.");
        }

        if (requiresAppPassword && authentication != AuthenticationMethod.Password)
        {
            throw new ArgumentException("Only providers that sign in with a password can require an app password.", nameof(requiresAppPassword));
        }

        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);
        if (!Enum.IsDefined(userNameForm))
        {
            throw new ArgumentOutOfRangeException(nameof(userNameForm), "The user name form is not a defined value.");
        }

        ArgumentNullException.ThrowIfNull(domains);
        string[] domainList = [.. domains];
        if (domainList.Length == 0)
        {
            throw new ArgumentException("A provider has at least one email domain.", nameof(domains));
        }

        if (!domainList.All(IsLowercaseAsciiDomain))
        {
            throw new ArgumentException("Email domains are lowercase ASCII.", nameof(domains));
        }

        if (domainList.Distinct(StringComparer.Ordinal).Count() != domainList.Length)
        {
            throw new ArgumentException("Email domains are listed once.", nameof(domains));
        }

        Id = id;
        DisplayName = displayName;
        Authentication = authentication;
        OAuthProvider = oAuthProvider;
        RequiresAppPassword = requiresAppPassword;
        Incoming = incoming;
        Outgoing = outgoing;
        UserNameForm = userNameForm;
        Domains = Array.AsReadOnly(domainList);
    }

    /// <summary>穩定的識別，寫入設定與日誌。</summary>
    public string Id { get; }

    /// <summary>品牌名稱，不翻譯。</summary>
    public string DisplayName { get; }

    /// <summary>收信與寄信伺服器共同的驗證方式。</summary>
    public AuthenticationMethod Authentication { get; }

    /// <summary>以 OAuth 驗證時登入的 OAuth 供應者；以密碼驗證時為 <see langword="null"/>。</summary>
    public OAuthProvider? OAuthProvider { get; }

    /// <summary>密碼是否必須是供應者產生的應用程式密碼（一般的登入密碼會被拒絕）；介面據此提示使用者。</summary>
    public bool RequiresAppPassword { get; }

    /// <summary>收信（IMAP）伺服器的預設。</summary>
    public ServerEndpoint Incoming { get; }

    /// <summary>寄信（SMTP）伺服器的預設。</summary>
    public ServerEndpoint Outgoing { get; }

    /// <summary>收信與寄信共同的使用者名稱形式。</summary>
    public UserNameForm UserNameForm { get; }

    /// <summary>所屬的電子郵件網域，小寫 ASCII；每個網域只屬於一個內建描述。</summary>
    public IReadOnlyList<string> Domains { get; }

    /// <summary>
    /// 通訊錄服務（CardDAV）的探索起點；供應者不提供 CardDAV 時為 <see langword="null"/>
    /// （Google 與 Microsoft 的通訊錄以它們自己的 API 同步，不走 CardDAV）。
    /// </summary>
    /// <exception cref="ArgumentException">設定的值不是絕對的 https 網址。</exception>
    public Uri? ContactsServer
    {
        get;
        init => field = RequireHttps(value, nameof(ContactsServer));
    }

    /// <summary>行事曆服務（CalDAV）的探索起點；供應者不提供 CalDAV 時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentException">設定的值不是絕對的 https 網址。</exception>
    public Uri? CalendarServer
    {
        get;
        init => field = RequireHttps(value, nameof(CalendarServer));
    }

    /// <summary>設定說明的資源鍵：<c>ProviderSetupHelp_</c> 加上 <see cref="Id"/>。</summary>
    public string SetupHelpResourceKey => SetupHelpResourceKeyPrefix + Id;

    public override string ToString() => Id;

    /// <summary>帳密會送往這些服務，只接受絕對的 https 網址。</summary>
    private static Uri? RequireHttps(Uri? value, string name) =>
        value is null || (value.IsAbsoluteUri && value.Scheme == Uri.UriSchemeHttps)
            ? value
            : throw new ArgumentException("A contacts or calendar server is an absolute https address.", name);

    private static bool IsLowercaseAsciiDomain(string domain) =>
        !string.IsNullOrEmpty(domain)
        && domain.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.')
        && !domain.StartsWith('.')
        && !domain.EndsWith('.');
}
