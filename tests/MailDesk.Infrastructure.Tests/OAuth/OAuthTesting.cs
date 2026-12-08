using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>「瀏覽器」替身：記下要開啟的網址，從不開啟真的瀏覽器。</summary>
internal sealed class FakeBrowser : ISystemBrowser
{
    private readonly TaskCompletionSource<Uri> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _openCount;

    /// <summary><see cref="TryOpen"/> 的回傳值：瀏覽器是否成功開啟。</summary>
    public bool Opens { get; set; } = true;

    public int OpenCount => Volatile.Read(ref _openCount);

    /// <summary>第一次被要求開啟的網址。</summary>
    public Task<Uri> Opened => _opened.Task;

    public bool TryOpen(Uri uri)
    {
        Interlocked.Increment(ref _openCount);
        _opened.TrySetResult(uri);
        return Opens;
    }
}

/// <summary>以真實的 HTTP 請求呼叫轉址接收器。</summary>
internal static class Loopback
{
    /// <summary>像瀏覽器一樣以 GET 前往轉址網址。</summary>
    public static async Task<(int Status, string Body)> GetAsync(Uri url, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        using HttpResponseMessage response = await client.GetAsync(url, cancellationToken);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    /// <summary>連到指定的位址送出 GET，用來分別驗證 IPv4 與 IPv6 的監聽。</summary>
    public static Task<(int Status, string Body)> GetAtAsync(IPAddress address, Uri url, CancellationToken cancellationToken) =>
        SendRawAsync(address, url.Port, Encoding.ASCII.GetBytes($"GET {url.PathAndQuery} HTTP/1.1\r\nHost: {url.Authority}\r\nConnection: close\r\n\r\n"), cancellationToken);

    /// <summary>送出任意位元組，讀到伺服器關閉連線為止，回傳狀態碼（無法解析時為 0）與內容。</summary>
    public static async Task<(int Status, string Body)> SendRawAsync(IPAddress address, int port, byte[] request, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(address.AddressFamily);
        await client.ConnectAsync(address, port, cancellationToken);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(request, cancellationToken);
        string response = await ReadToEndAsync(stream, cancellationToken);
        return Parse(response);
    }

    public static async Task<string> ReadToEndAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static (int Status, string Body) Parse(string response)
    {
        string[] statusLine = response.Split("\r\n", 2)[0].Split(' ');
        int status = statusLine.Length > 1 && int.TryParse(statusLine[1], out int code) ? code : 0;
        int bodyStart = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (status, bodyStart < 0 ? string.Empty : response[(bodyStart + 4)..]);
    }

    /// <summary>連線是否被拒絕（沒有在監聽）。</summary>
    public static async Task<bool> RefusesAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(address.AddressFamily);
        try
        {
            await client.ConnectAsync(address, port, cancellationToken);
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }
}

/// <summary>所有元件共用的日誌，記下格式化後的訊息與例外的完整文字。</summary>
internal sealed class TestLog
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, string Category, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Category, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public ILogger<T> For<T>() => new SinkLogger<T>(this);

    private void Add(LogLevel level, string category, string message)
    {
        lock (_gate)
        {
            _entries.Add((level, category, message));
        }
    }

    private sealed class SinkLogger<T>(TestLog log) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Add(logLevel, typeof(T).Name, formatter(state, exception) + (exception is null ? string.Empty : " | " + exception));
    }
}

/// <summary>一次完整登入的紀錄。</summary>
internal sealed record SignInRun(
    OAuthSignInResult Result,
    int RedirectStatus,
    string RedirectBody,
    Uri AuthorizationUri,
    Uri RedirectUri,
    IReadOnlyList<OAuthAuthorizationStarted> Started);

/// <summary>
/// OAuth 測試的組合：手動的時間、共用的日誌、記憶體中的機密、兩個假的授權伺服器（Google 與 Microsoft）、「瀏覽器」替身，
/// 以及以它們組成的權杖管理、授權流程與憑證來源。
/// </summary>
/// <remarks>
/// 釋放時檢查機密不外洩：所有日誌訊息，以及測試交給 <see cref="Observe"/> 的結果與例外（訊息與 <see cref="object.ToString"/>），
/// 都不得含有假伺服器發出或收到的任何機密值（授權碼、code verifier、access token、refresh token、用戶端密鑰）。
/// </remarks>
internal sealed class OAuthHarness : IAsyncDisposable
{
    /// <summary>虛構的 Google 桌面用戶端識別碼。</summary>
    public const string GoogleClientId = "fictional-desktop-client.example.com";

    /// <summary>虛構的 Microsoft 應用程式識別碼。</summary>
    public const string MicrosoftClientId = "00000000-0000-4000-8000-0000000000aa";

    public static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>等待非同步事件的上限；正常情況下都在毫秒內完成。</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly List<string> _observed = [];

    public OAuthHarness(string? microsoftTenant = null)
    {
        string googleSecret = "client-secret-" + Guid.NewGuid().ToString("N");
        GoogleClient = new OAuthClientRegistration(OAuthProvider.Google, GoogleClientId, Secrets.Create(googleSecret), null);
        MicrosoftClient = new OAuthClientRegistration(OAuthProvider.Microsoft, MicrosoftClientId, null, microsoftTenant);
        Google = new FakeAuthorizationServer(GoogleClient, googleSecret);
        Microsoft = new FakeAuthorizationServer(MicrosoftClient, null);
        Http = new HttpClient(new FakeAuthorizationServers(Google, Microsoft));
        Tokens = new OAuthTokenManager(Http, Secrets, Time, Log.For<OAuthTokenManager>());
        Authorizer = new OAuthAuthorizer(Tokens, Secrets, Browser, Time, Log.For<OAuthAuthorizer>());
        Credentials = new MailCredentialSource(Secrets, Tokens);
    }

    public ManualTimeProvider Time { get; } = new(Start);

    public TestLog Log { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public FakeBrowser Browser { get; } = new();

    public OAuthClientRegistration GoogleClient { get; }

    public OAuthClientRegistration MicrosoftClient { get; }

    public FakeAuthorizationServer Google { get; }

    public FakeAuthorizationServer Microsoft { get; }

    public HttpClient Http { get; }

    public OAuthTokenManager Tokens { get; }

    public OAuthAuthorizer Authorizer { get; }

    public MailCredentialSource Credentials { get; }

    public FakeAuthorizationServer ServerFor(OAuthClientRegistration client) =>
        client.Provider == OAuthProvider.Google ? Google : Microsoft;

    /// <summary>以「瀏覽器」替身跑完整個登入：等瀏覽器被要求開啟、由假伺服器授權，再以真實的 HTTP 請求前往轉址網址。</summary>
    public async Task<SignInRun> SignInAsync(OAuthClientRegistration client, string? expectedAddress, CancellationToken cancellationToken)
    {
        var started = new List<OAuthAuthorizationStarted>();
        Task<OAuthSignInResult> signIn = Authorizer.SignInAsync(client, expectedAddress, started.Add, cancellationToken);
        Uri authorization = await Browser.Opened.WaitAsync(Patience, cancellationToken);
        Uri redirect = ServerFor(client).Authorize(authorization);
        (int status, string body) = await Loopback.GetAsync(redirect, cancellationToken);
        OAuthSignInResult result = await signIn.WaitAsync(Patience, cancellationToken);

        // 郵件的登入只要求登入時的範圍（漸進同意才會多帶），交換授權碼時也一樣
        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        Assert.Equal(descriptor.ScopeParameter, ServerFor(client).LastAuthorizationScope);
        foreach (IReadOnlyDictionary<string, string> form in ServerFor(client).TokenRequests.Where(form => form.GetValueOrDefault("grant_type") == "authorization_code"))
        {
            Assert.Equal(descriptor.SendsScopeInTokenRequests ? descriptor.ScopeParameter : null, form.GetValueOrDefault("scope"));
        }

        Observe(result);
        foreach (OAuthAuthorizationStarted item in started)
        {
            Observe(item);
        }

        return new SignInRun(result, status, body, authorization, redirect, started);
    }

    /// <summary>以已登入過的狀態開始：伺服器發出一個 refresh token，存成機密。</summary>
    public SecretId ProvisionRefreshToken(FakeAuthorizationServer server) => Secrets.Create(server.ProvisionRefreshToken());

    /// <summary>以 <paramref name="refreshToken"/> 組成收信與寄信都以 OAuth 驗證的連線設定。</summary>
    public static AccountConnectionSettings OAuthSettings(OAuthClientRegistration client, SecretId refreshToken) =>
        new(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "imap-user@example.com", AuthenticationMethod.OAuth2, refreshToken),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "smtp-user@example.com", AuthenticationMethod.OAuth2, refreshToken),
            client);

    /// <summary>執行 <paramref name="action"/>，預期它以 <see cref="MailErrorException"/> 失敗，並把例外交給外洩檢查。</summary>
    public async Task<MailError> FailureOfAsync(Func<Task> action)
    {
        MailErrorException exception = await Assert.ThrowsAsync<MailErrorException>(action);
        Observe(exception);
        return exception.Error;
    }

    /// <summary>把結果或例外的文字交給外洩檢查：例外取訊息與完整的 <see cref="object.ToString"/>。</summary>
    public void Observe(object? value)
    {
        lock (_gate)
        {
            if (value is Exception exception)
            {
                _observed.Add(exception.Message);
            }

            _observed.Add(value?.ToString() ?? string.Empty);
        }
    }

    /// <summary>假伺服器經手的所有機密值，以及曾經存入機密儲存的每一個值（例如密碼）。</summary>
    public IReadOnlyList<string> SensitiveValues =>
        [.. Google.SensitiveValues.Concat(Microsoft.SensitiveValues).Concat(Secrets.EverStored).Distinct(StringComparer.Ordinal)];

    public void AssertNoSecretsLeaked()
    {
        string[] sensitive = [.. SensitiveValues];
        List<string> texts;
        lock (_gate)
        {
            texts = [.. _observed, .. Log.Entries.Select(entry => entry.Message)];
        }

        foreach (string text in texts)
        {
            foreach (string value in sensitive)
            {
                Assert.False(text.Contains(value, StringComparison.Ordinal), $"A secret value leaked into: {text}");
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        Http.Dispose();
        AssertNoSecretsLeaked();
        return ValueTask.CompletedTask;
    }
}
