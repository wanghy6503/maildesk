using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 一個 OAuth 供應者的描述：端點、範圍、額外的授權參數、轉址位址的形式、是否需要用戶端密鑰，
/// 以及帳號位址取自 id_token 的哪些宣告。供應者之間的差異只在這裡；之後以真實帳號驗證發現不符時只改描述。
/// </summary>
/// <remarks>
/// 建構時檢查每個端點都是絕對的 https 網址：授權網址只能指向這裡的端點，權杖與撤銷請求帶有機密，不得以明文送出。
/// 端點中的 <c>{tenant}</c> 換成用戶端的租用戶（Microsoft），沒有時使用預設的租用戶。
/// </remarks>
public sealed class OAuthProviderDescriptor
{
    /// <summary>端點中代表租用戶的位置。</summary>
    public const string TenantPlaceholder = "{tenant}";

    /// <summary>
    /// 授權網址中由流程本身決定、描述不得覆寫的參數。必須宣告在內建描述之前：靜態欄位依宣告順序初始化，
    /// 內建描述的建構會用到它。
    /// </summary>
    private static readonly HashSet<string> ReservedParameters = new(StringComparer.Ordinal)
    {
        "client_id", "redirect_uri", "response_type", "scope", "state", "code_challenge", "code_challenge_method",
    };

    /// <summary>Google：授權碼與 refresh token 都綁定桌面用戶端，權杖請求必須附上用戶端密鑰。</summary>
    public static OAuthProviderDescriptor Google { get; } = new(
        OAuthProvider.Google,
        authorizationEndpoint: "https://accounts.google.com/o/oauth2/v2/auth",
        tokenEndpoint: "https://oauth2.googleapis.com/token",
        revocationEndpoint: "https://oauth2.googleapis.com/revoke",
        scopes: ["https://mail.google.com/", "openid", "email"],
        mailScopes: ["https://mail.google.com/"],

        // offline 與 consent 讓每次登入的回應都帶有 refresh token，即使使用者先前已同意過
        authorizationParameters: [new("access_type", "offline"), new("prompt", "consent")],
        redirectHost: "127.0.0.1",
        redirectPath: "/",
        requiresClientSecret: true,
        sendsScopeInTokenRequests: false,
        addressClaims: ["email"],
        defaultTenant: null,

        // 通訊錄與行事曆在開啟同步時以漸進同意另外取得；People API 的讀寫與 CalDAV 都需要完整的範圍
        additionalScopes: new Dictionary<OAuthScopeKind, IReadOnlyList<string>>
        {
            [OAuthScopeKind.Contacts] = ["https://www.googleapis.com/auth/contacts"],
            [OAuthScopeKind.Calendar] = ["https://www.googleapis.com/auth/calendar"],
        });

    /// <summary>
    /// Microsoft（Outlook.com 與 Microsoft 365）：公開用戶端，沒有密鑰；端點依租用戶而定。
    /// IMAP 與 SMTP 的 access token 屬於 Outlook 資源，權杖請求（交換與刷新）都要帶範圍，否則可能拿到其他資源的權杖。
    /// Microsoft 沒有撤銷 refresh token 的端點。
    /// </summary>
    public static OAuthProviderDescriptor Microsoft { get; } = new(
        OAuthProvider.Microsoft,
        authorizationEndpoint: "https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize",
        tokenEndpoint: "https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token",
        revocationEndpoint: null,
        scopes: ["https://outlook.office.com/IMAP.AccessAsUser.All", "https://outlook.office.com/SMTP.Send", "offline_access", "openid", "email"],
        mailScopes: ["https://outlook.office.com/IMAP.AccessAsUser.All", "https://outlook.office.com/SMTP.Send"],
        authorizationParameters: [new("prompt", "select_account")],

        // 使用者在入口網站註冊的是 http://localhost；Microsoft 比對 localhost 的轉址位址時不比對埠號
        redirectHost: "localhost",
        redirectPath: "/",
        requiresClientSecret: false,
        sendsScopeInTokenRequests: true,

        // 個人帳號與部分組織帳號沒有 email 宣告，這時 preferred_username 是登入用的位址
        addressClaims: ["email", "preferred_username"],
        defaultTenant: "common",

        // 通訊錄屬於 Graph 資源；行事曆不支援（Graph 的事件模型不是 iCalendar）
        additionalScopes: new Dictionary<OAuthScopeKind, IReadOnlyList<string>>
        {
            [OAuthScopeKind.Contacts] = ["https://graph.microsoft.com/Contacts.ReadWrite"],
        });

    /// <param name="provider">供應者。</param>
    /// <param name="authorizationEndpoint">授權端點；可以含有 <see cref="TenantPlaceholder"/>。</param>
    /// <param name="tokenEndpoint">權杖端點；可以含有 <see cref="TenantPlaceholder"/>。</param>
    /// <param name="revocationEndpoint">撤銷端點；供應者沒有時為 <see langword="null"/>。</param>
    /// <param name="scopes">授權請求的所有範圍。</param>
    /// <param name="mailScopes">郵件所需的範圍，必須是 <paramref name="scopes"/> 的一部分；授予的範圍缺少任何一個時登入失敗。</param>
    /// <param name="authorizationParameters">授權網址的額外參數。</param>
    /// <param name="redirectHost">轉址位址的主機名稱：<c>127.0.0.1</c>，或 <c>localhost</c>（同時在 IPv4 與 IPv6 的回送位址監聽）。</param>
    /// <param name="redirectPath">轉址的路徑，以 <c>/</c> 開頭；根路徑 <c>/</c> 在轉址位址中省略，與使用者註冊的不含路徑的位址相同。</param>
    /// <param name="requiresClientSecret">權杖請求是否附上用戶端密鑰。</param>
    /// <param name="sendsScopeInTokenRequests">權杖請求（交換與刷新）是否附上範圍。</param>
    /// <param name="addressClaims">帳號位址依序取自 id_token 的這些宣告，第一個有值的為準。</param>
    /// <param name="defaultTenant">端點含有租用戶時，用戶端沒有指定租用戶所使用的值。</param>
    /// <param name="additionalScopes">郵件以外的範圍（通訊錄、行事曆），以漸進同意取得；沒有列出的種類不支援。</param>
    /// <exception cref="ArgumentException">任何一個值不合法，例如端點不是絕對的 https 網址。</exception>
    public OAuthProviderDescriptor(
        OAuthProvider provider,
        string authorizationEndpoint,
        string tokenEndpoint,
        string? revocationEndpoint,
        IReadOnlyList<string> scopes,
        IReadOnlyList<string> mailScopes,
        IReadOnlyList<KeyValuePair<string, string>> authorizationParameters,
        string redirectHost,
        string redirectPath,
        bool requiresClientSecret,
        bool sendsScopeInTokenRequests,
        IReadOnlyList<string> addressClaims,
        string? defaultTenant,
        IReadOnlyDictionary<OAuthScopeKind, IReadOnlyList<string>>? additionalScopes = null)
    {
        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentOutOfRangeException(nameof(provider), "The OAuth provider is not a defined value.");
        }

        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(mailScopes);
        ArgumentNullException.ThrowIfNull(authorizationParameters);
        ArgumentNullException.ThrowIfNull(addressClaims);
        bool usesTenant = new[] { authorizationEndpoint, tokenEndpoint, revocationEndpoint }.Any(endpoint => endpoint?.Contains(TenantPlaceholder, StringComparison.Ordinal) == true);
        if (usesTenant && string.IsNullOrWhiteSpace(defaultTenant))
        {
            throw new ArgumentException("An endpoint that depends on the tenant needs a default tenant.", nameof(defaultTenant));
        }

        RequireHttps(authorizationEndpoint, defaultTenant, nameof(authorizationEndpoint));
        RequireHttps(tokenEndpoint, defaultTenant, nameof(tokenEndpoint));
        if (revocationEndpoint is not null)
        {
            RequireHttps(revocationEndpoint, defaultTenant, nameof(revocationEndpoint));
        }

        if (scopes.Count == 0 || scopes.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("Scopes must be non-empty and contain no white space.", nameof(scopes));
        }

        if (mailScopes.Count == 0 || mailScopes.Any(scope => !scopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw new ArgumentException("The mail scopes must be among the requested scopes.", nameof(mailScopes));
        }

        if (authorizationParameters.Any(parameter => string.IsNullOrWhiteSpace(parameter.Key) || parameter.Value is null || ReservedParameters.Contains(parameter.Key)))
        {
            throw new ArgumentException("Extra authorization parameters must be named and must not replace the parameters of the flow.", nameof(authorizationParameters));
        }

        if (redirectHost is not ("127.0.0.1" or "localhost"))
        {
            throw new ArgumentException("The redirect host must be 127.0.0.1 or localhost.", nameof(redirectHost));
        }

        if (string.IsNullOrEmpty(redirectPath) || redirectPath[0] != '/' || redirectPath.Any(c => c is '?' or '#' || char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            throw new ArgumentException("The redirect path must start with '/' and contain no query, fragment or white space.", nameof(redirectPath));
        }

        if (addressClaims.Count == 0 || addressClaims.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("At least one claim must name the account address.", nameof(addressClaims));
        }

        additionalScopes ??= new Dictionary<OAuthScopeKind, IReadOnlyList<string>>();
        if (additionalScopes.ContainsKey(OAuthScopeKind.Mail)
            || additionalScopes.Values.Any(list => list is null || list.Count == 0 || list.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace))))
        {
            throw new ArgumentException("Additional scopes must name non-mail kinds and contain non-empty scopes without white space.", nameof(additionalScopes));
        }

        Provider = provider;
        _additionalScopes = additionalScopes.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[.. pair.Value]);
        AuthorizationEndpoint = authorizationEndpoint;
        TokenEndpoint = tokenEndpoint;
        RevocationEndpoint = revocationEndpoint;
        Scopes = [.. scopes];
        MailScopes = [.. mailScopes];
        AuthorizationParameters = [.. authorizationParameters];
        RedirectHost = redirectHost;
        RedirectPath = redirectPath;
        RequiresClientSecret = requiresClientSecret;
        SendsScopeInTokenRequests = sendsScopeInTokenRequests;
        AddressClaims = [.. addressClaims];
        DefaultTenant = defaultTenant;
    }

    private readonly Dictionary<OAuthScopeKind, IReadOnlyList<string>> _additionalScopes;

    public OAuthProvider Provider { get; }

    /// <summary>授權端點的範本；可能含有 <see cref="TenantPlaceholder"/>。</summary>
    public string AuthorizationEndpoint { get; }

    /// <summary>權杖端點的範本；可能含有 <see cref="TenantPlaceholder"/>。</summary>
    public string TokenEndpoint { get; }

    /// <summary>撤銷端點的範本；沒有時為 <see langword="null"/>。</summary>
    public string? RevocationEndpoint { get; }

    public IReadOnlyList<string> Scopes { get; }

    public IReadOnlyList<string> MailScopes { get; }

    public IReadOnlyList<KeyValuePair<string, string>> AuthorizationParameters { get; }

    public string RedirectHost { get; }

    public string RedirectPath { get; }

    public bool RequiresClientSecret { get; }

    public bool SendsScopeInTokenRequests { get; }

    public IReadOnlyList<string> AddressClaims { get; }

    public string? DefaultTenant { get; }

    /// <summary>以空白分隔的範圍，用在授權網址與權杖請求中。</summary>
    public string ScopeParameter => string.Join(' ', Scopes);

    /// <summary>這個供應者可以取得 <paramref name="kind"/> 的範圍（郵件一定可以）。</summary>
    public bool Supports(OAuthScopeKind kind) => kind == OAuthScopeKind.Mail || _additionalScopes.ContainsKey(kind);

    /// <summary><paramref name="kind"/> 所需的範圍：郵件是 <see cref="MailScopes"/>；不支援的種類是空的。</summary>
    public IReadOnlyList<string> ScopesFor(OAuthScopeKind kind) =>
        kind == OAuthScopeKind.Mail ? MailScopes : _additionalScopes.GetValueOrDefault(kind) ?? [];

    /// <summary>
    /// 漸進同意的授權請求的範圍：登入時的全部範圍，加上 <paramref name="kinds"/> 的範圍（已授予的與這次要取得的）。
    /// 桌面應用程式的授權請求不會自動包含先前授予的範圍，所以明確列出全部，新的 refresh token 才涵蓋所有種類。
    /// </summary>
    public string ConsentScopeParameter(IEnumerable<OAuthScopeKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return string.Join(' ', Scopes.Concat(kinds.Where(kind => kind != OAuthScopeKind.Mail).SelectMany(ScopesFor)).Distinct(StringComparer.Ordinal));
    }

    /// <summary>
    /// 刷新請求中 <paramref name="kind"/> 的範圍：郵件是 <see cref="ScopeParameter"/>；其他種類是那個資源的範圍加上登入時不屬於任何資源的範圍
    /// （例如 <c>offline_access</c>），因為一個權杖請求只能針對一個資源。
    /// </summary>
    public string TokenScopeParameter(OAuthScopeKind kind) =>
        kind == OAuthScopeKind.Mail
            ? ScopeParameter
            : string.Join(' ', ScopesFor(kind).Concat(Scopes.Where(scope => !scope.Contains('/', StringComparison.Ordinal))).Distinct(StringComparer.Ordinal));

    public static OAuthProviderDescriptor For(OAuthProvider provider) => provider switch
    {
        OAuthProvider.Google => Google,
        OAuthProvider.Microsoft => Microsoft,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), "The OAuth provider is not a defined value."),
    };

    /// <summary>用戶端的授權端點。</summary>
    /// <exception cref="ArgumentException">用戶端屬於另一個供應者。</exception>
    public Uri AuthorizationEndpointFor(OAuthClientRegistration client) => Resolve(AuthorizationEndpoint, client);

    /// <summary>用戶端的權杖端點。</summary>
    /// <exception cref="ArgumentException">用戶端屬於另一個供應者。</exception>
    public Uri TokenEndpointFor(OAuthClientRegistration client) => Resolve(TokenEndpoint, client);

    /// <summary>用戶端的撤銷端點；供應者沒有時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentException">用戶端屬於另一個供應者。</exception>
    public Uri? RevocationEndpointFor(OAuthClientRegistration client) => RevocationEndpoint is null ? null : Resolve(RevocationEndpoint, client);

    /// <summary>
    /// 轉址位址：<c>http://主機:埠</c>，路徑不是根路徑時接在後面。以字串表示，因為 <see cref="Uri"/> 會在根路徑補上 <c>/</c>，
    /// 而授權請求與權杖交換中的 <c>redirect_uri</c> 必須逐字相同。
    /// </summary>
    public string RedirectUriFor(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        string path = RedirectPath == "/" ? string.Empty : RedirectPath;
        return $"http://{RedirectHost}:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}{path}";
    }

    public override string ToString() => $"{Provider} OAuth";

    private static void RequireHttps(string? template, string? defaultTenant, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(template)
            || !Uri.TryCreate(Substitute(template, defaultTenant ?? "common"), UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("OAuth endpoints must be absolute https addresses without query, fragment or user information.", parameterName);
        }
    }

    private static string Substitute(string template, string tenant) => template.Replace(TenantPlaceholder, tenant, StringComparison.Ordinal);

    private Uri Resolve(string template, OAuthClientRegistration client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (client.Provider != Provider)
        {
            throw new ArgumentException($"The client belongs to {client.Provider}, not {Provider}.", nameof(client));
        }

        // 租用戶已由用戶端登錄限制為 GUID 或網域名稱會用到的字元，代入後仍是同一個主機上的 https 網址；這裡再確認一次
        var uri = new Uri(Substitute(template, client.Tenant ?? DefaultTenant ?? string.Empty), UriKind.Absolute);
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.Query))
        {
            throw new ArgumentException("The tenant does not produce an https endpoint.", nameof(client));
        }

        return uri;
    }
}
