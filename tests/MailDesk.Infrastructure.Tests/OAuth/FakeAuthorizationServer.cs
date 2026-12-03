using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>
/// 行程內假的授權伺服器，模擬一個供應者的授權、權杖與撤銷端點。授權端點由「瀏覽器」替身以 <see cref="Authorize"/> 呼叫；
/// 權杖與撤銷端點經由注入 <see cref="HttpClient"/> 的 <see cref="FakeAuthorizationServers"/> 處理，不連到任何真實的伺服器。
/// </summary>
/// <remarks>
/// 它像真的伺服器一樣核對：授權請求的參數、授權碼只能使用一次、以 S256 驗證 code verifier、轉址位址與授權時相同、
/// 用戶端識別碼與密鑰（Google 必須有、Microsoft 不得有）、Microsoft 的權杖請求帶有範圍、refresh token 是目前有效的那一個。
/// 它發出或收到的每一個機密值都記在 <see cref="SensitiveValues"/>，供日誌與例外的外洩檢查搜尋。
/// </remarks>
internal sealed class FakeAuthorizationServer
{
    private readonly Lock _gate = new();
    private readonly OAuthProviderDescriptor _descriptor;
    private readonly Dictionary<string, (string Challenge, string RedirectUri)> _codes = new(StringComparer.Ordinal);
    private readonly List<string> _sensitive = [];
    private readonly List<IReadOnlyDictionary<string, string>> _tokenRequests = [];
    private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _injected = new();
    private readonly TaskCompletionSource _refreshArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _tokenRequestArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _counter;
    private int _revocations;

    public FakeAuthorizationServer(OAuthClientRegistration client, string? clientSecretValue)
    {
        Client = client;
        _descriptor = OAuthProviderDescriptor.For(client.Provider);
        ClientSecretValue = clientSecretValue;
        if (clientSecretValue is not null)
        {
            _sensitive.Add(clientSecretValue);
        }
    }

    public OAuthClientRegistration Client { get; }

    public string? ClientSecretValue { get; }

    /// <summary>id_token 中的帳號位址。</summary>
    public string Address { get; set; } = "user@example.com";

    /// <summary>位址放在 id_token 的哪個宣告。</summary>
    public string AddressClaim { get; set; } = "email";

    /// <summary>回應的 <c>scope</c>；<see langword="null"/> 時回傳請求的範圍。</summary>
    public string? GrantedScope { get; set; }

    /// <summary>回應不含 <c>scope</c> 欄位。</summary>
    public bool OmitScope { get; set; }

    public bool IssueRefreshToken { get; set; } = true;

    /// <summary>每次刷新都發出新的 refresh token，舊的立即失效。</summary>
    public bool RotateRefreshTokens { get; set; }

    /// <summary>回應的 <c>expires_in</c>；<see langword="null"/> 時不含這個欄位。</summary>
    public long? ExpiresIn { get; set; } = 3600;

    /// <summary>授權端點以這個錯誤轉址回去（例如使用者拒絕時的 <c>access_denied</c>）；<see langword="null"/> 時發出授權碼。</summary>
    public string? AuthorizationError { get; set; }

    /// <summary>設定時，刷新請求等它完成才回應。</summary>
    public TaskCompletionSource? RefreshGate { get; set; }

    public string? CurrentRefreshToken { get; private set; }

    public string? LastAccessToken { get; private set; }

    public bool RefreshTokenRevoked { get; private set; }

    public int RevocationRequests => Volatile.Read(ref _revocations);

    /// <summary>第一個刷新請求到達時完成。</summary>
    public Task RefreshArrived => _refreshArrived.Task;

    /// <summary>第一個權杖請求（任何授權類型）到達時完成。</summary>
    public Task TokenRequestArrived => _tokenRequestArrived.Task;

    public IReadOnlyList<string> SensitiveValues
    {
        get
        {
            lock (_gate)
            {
                return [.. _sensitive];
            }
        }
    }

    /// <summary>權杖端點收到的每個表單，依到達的順序。</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> TokenRequests
    {
        get
        {
            lock (_gate)
            {
                return [.. _tokenRequests];
            }
        }
    }

    public IReadOnlyList<string> GrantTypes => [.. TokenRequests.Select(form => form.GetValueOrDefault("grant_type") ?? "-")];

    /// <summary>發出一個有效的 refresh token，像使用者先前已經登入過。</summary>
    public string ProvisionRefreshToken()
    {
        lock (_gate)
        {
            CurrentRefreshToken = NewValue("refresh");
            RefreshTokenRevoked = false;
            return CurrentRefreshToken;
        }
    }

    /// <summary>refresh token 被撤銷，像使用者在帳號的安全設定中移除了應用程式。</summary>
    public void RevokeRefreshToken()
    {
        lock (_gate)
        {
            RefreshTokenRevoked = true;
        }
    }

    /// <summary>下一個權杖或撤銷請求（表單照常記錄）改由 <paramref name="respond"/> 回應。</summary>
    public void Inject(Func<CancellationToken, Task<HttpResponseMessage>> respond)
    {
        lock (_gate)
        {
            _injected.Enqueue(respond);
        }
    }

    public void InjectResponse(HttpStatusCode status, string body, string mediaType = "application/json") =>
        Inject(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) }));

    /// <summary>
    /// 授權端點：核對授權網址，發出授權碼（或以 <see cref="AuthorizationError"/> 拒絕），回傳瀏覽器接著要前往的轉址網址。
    /// </summary>
    public Uri Authorize(Uri authorizationUri)
    {
        Assert.Equal(_descriptor.AuthorizationEndpointFor(Client).AbsoluteUri, authorizationUri.GetLeftPart(UriPartial.Path));
        Dictionary<string, string> query = ParseForm(authorizationUri.Query.TrimStart('?'));
        Assert.Equal(Client.ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal(_descriptor.ScopeParameter, query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(43, query["code_challenge"].Length);
        Assert.Equal(43, query["state"].Length);
        foreach ((string name, string value) in _descriptor.AuthorizationParameters)
        {
            Assert.Equal(value, query[name]);
        }

        string redirectUri = query["redirect_uri"];
        Assert.Matches($"^http://{Regex.Escape(_descriptor.RedirectHost)}:[0-9]+$", redirectUri);
        string state = Uri.EscapeDataString(query["state"]);
        lock (_gate)
        {
            if (AuthorizationError is { } error)
            {
                return new Uri($"{redirectUri}/?error={Uri.EscapeDataString(error)}&state={state}");
            }

            string code = NewValue("code");
            _codes.Add(code, (query["code_challenge"], redirectUri));

            // 真實的供應者會附上其他參數；接收器必須忽略它們
            string extra = Client.Provider == OAuthProvider.Google
                ? "&scope=" + Uri.EscapeDataString(_descriptor.ScopeParameter) + "&authuser=0&prompt=consent"
                : "&session_state=" + Guid.NewGuid().ToString("D");
            return new Uri($"{redirectUri}/?code={Uri.EscapeDataString(code)}&state={state}{extra}");
        }
    }

    /// <summary>處理送往這個供應者端點的請求；不是它的端點時回傳 <see langword="null"/>。</summary>
    public async Task<HttpResponseMessage?> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string target = request.RequestUri!.AbsoluteUri;
        bool isToken = target == _descriptor.TokenEndpointFor(Client).AbsoluteUri;
        bool isRevocation = target == _descriptor.RevocationEndpointFor(Client)?.AbsoluteUri;
        if (!isToken && !isRevocation)
        {
            return null;
        }

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType?.MediaType);
        Dictionary<string, string> form = ParseForm(await request.Content.ReadAsStringAsync(cancellationToken));
        Func<CancellationToken, Task<HttpResponseMessage>>? injected;
        lock (_gate)
        {
            foreach (string key in new[] { "code", "code_verifier", "refresh_token", "client_secret", "token" })
            {
                if (form.TryGetValue(key, out string? value) && value.Length > 0)
                {
                    _sensitive.Add(value);
                }
            }

            if (isToken)
            {
                _tokenRequests.Add(form);
            }

            injected = _injected.Count > 0 ? _injected.Dequeue() : null;
        }

        if (isRevocation)
        {
            Interlocked.Increment(ref _revocations);
            return injected is not null ? await injected(cancellationToken) : Revoke(form);
        }

        _tokenRequestArrived.TrySetResult();
        if (form.GetValueOrDefault("grant_type") == "refresh_token")
        {
            _refreshArrived.TrySetResult();
            if (RefreshGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }
        }

        if (injected is not null)
        {
            return await injected(cancellationToken);
        }

        return form.GetValueOrDefault("grant_type") switch
        {
            "authorization_code" => ExchangeCode(form),
            "refresh_token" => Refresh(form),
            _ => Error(HttpStatusCode.BadRequest, "unsupported_grant_type"),
        };
    }

    /// <summary>Microsoft 形式的錯誤回應：error、數字的 error_codes、追蹤識別碼，以及含有 AADSTS 代碼的描述文字。</summary>
    public static string MicrosoftError(string error, long[] codes, Guid traceId, Guid correlationId) =>
        new JsonObject
        {
            ["error"] = error,
            ["error_description"] = $"AADSTS{codes.FirstOrDefault()}: description text that must not be parsed.",
            ["error_codes"] = new JsonArray([.. codes.Select(code => JsonValue.Create(code))]),
            ["timestamp"] = "2026-12-01 00:00:00Z",
            ["trace_id"] = traceId.ToString("D"),
            ["correlation_id"] = correlationId.ToString("D"),
        }.ToJsonString();

    private static Dictionary<string, string> ParseForm(string content)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in content.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string name = Uri.UnescapeDataString(pair[..equals].Replace('+', ' '));
            string value = Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
            Assert.True(form.TryAdd(name, value), $"Parameter {name} appears more than once.");
        }

        return form;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, JsonObject body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string error) =>
        Json(status, new JsonObject { ["error"] = error, ["error_description"] = "Rejected by the fake authorization server." });

    private static string S256(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private HttpResponseMessage ExchangeCode(Dictionary<string, string> form)
    {
        lock (_gate)
        {
            // 授權碼不論成功與否都只能使用一次
            if (!_codes.Remove(form.GetValueOrDefault("code") ?? string.Empty, out (string Challenge, string RedirectUri) pending))
            {
                return Error(HttpStatusCode.BadRequest, "invalid_grant");
            }

            if (AuthenticateClient(form) is { } rejected)
            {
                return rejected;
            }

            if (form.GetValueOrDefault("redirect_uri") != pending.RedirectUri
                || !form.TryGetValue("code_verifier", out string? verifier)
                || S256(verifier) != pending.Challenge)
            {
                return Error(HttpStatusCode.BadRequest, "invalid_grant");
            }

            JsonObject body = IssueAccessToken();
            if (IssueRefreshToken)
            {
                CurrentRefreshToken = NewValue("refresh");
                RefreshTokenRevoked = false;
                body["refresh_token"] = CurrentRefreshToken;
            }

            body["id_token"] = IdToken();
            return Json(HttpStatusCode.OK, body);
        }
    }

    private HttpResponseMessage Refresh(Dictionary<string, string> form)
    {
        lock (_gate)
        {
            if (AuthenticateClient(form) is { } rejected)
            {
                return rejected;
            }

            if (RefreshTokenRevoked || CurrentRefreshToken is null || form.GetValueOrDefault("refresh_token") != CurrentRefreshToken)
            {
                return Error(HttpStatusCode.BadRequest, "invalid_grant");
            }

            JsonObject body = IssueAccessToken();
            if (RotateRefreshTokens)
            {
                CurrentRefreshToken = NewValue("refresh");
                body["refresh_token"] = CurrentRefreshToken;
            }

            return Json(HttpStatusCode.OK, body);
        }
    }

    private HttpResponseMessage Revoke(Dictionary<string, string> form)
    {
        lock (_gate)
        {
            if (CurrentRefreshToken is null || RefreshTokenRevoked || form.GetValueOrDefault("token") != CurrentRefreshToken)
            {
                return Error(HttpStatusCode.BadRequest, "invalid_token");
            }

            RefreshTokenRevoked = true;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>用戶端驗證與範圍：Google 必須附上正確的密鑰；Microsoft 不得附上密鑰，而且必須帶範圍。</summary>
    private HttpResponseMessage? AuthenticateClient(Dictionary<string, string> form)
    {
        if (form.GetValueOrDefault("client_id") != Client.ClientId)
        {
            return Error(HttpStatusCode.BadRequest, "unauthorized_client");
        }

        bool secretMatches = ClientSecretValue is null
            ? !form.ContainsKey("client_secret")
            : form.GetValueOrDefault("client_secret") == ClientSecretValue;
        if (!secretMatches)
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_client");
        }

        if (_descriptor.SendsScopeInTokenRequests != form.ContainsKey("scope")
            || (form.TryGetValue("scope", out string? scope) && scope != _descriptor.ScopeParameter))
        {
            return Error(HttpStatusCode.BadRequest, "invalid_scope");
        }

        return null;
    }

    private JsonObject IssueAccessToken()
    {
        LastAccessToken = NewValue("access");
        var body = new JsonObject { ["access_token"] = LastAccessToken, ["token_type"] = "Bearer" };
        if (ExpiresIn is { } expiresIn)
        {
            body["expires_in"] = expiresIn;
        }

        if (!OmitScope)
        {
            body["scope"] = GrantedScope ?? _descriptor.ScopeParameter;
        }

        return body;
    }

    private string IdToken()
    {
        string header = Base64Url.EncodeToString("""{"alg":"RS256","typ":"JWT"}"""u8);
        var claims = new JsonObject
        {
            ["iss"] = "https://issuer.example.com",
            ["aud"] = Client.ClientId,
            ["sub"] = "subject-of-the-test-account",
            [AddressClaim] = Address,
        };
        string payload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString()));
        return $"{header}.{payload}.c2lnbmF0dXJlLW5vdC1jaGVja2Vk";
    }

    /// <summary>獨特的機密值，記入外洩檢查的清單。必須在持有 <see cref="_gate"/> 時呼叫。</summary>
    private string NewValue(string kind)
    {
        string value = $"{kind}-{++_counter}-{Guid.NewGuid():N}";
        _sensitive.Add(value);
        return value;
    }
}

/// <summary>注入 <see cref="HttpClient"/> 的處理常式：把請求交給負責該端點的假伺服器；其他網址一律 404，從不連到網路。</summary>
internal sealed class FakeAuthorizationServers(params FakeAuthorizationServer[] servers) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        foreach (FakeAuthorizationServer server in servers)
        {
            if (await server.HandleAsync(request, cancellationToken) is { } response)
            {
                return response;
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
