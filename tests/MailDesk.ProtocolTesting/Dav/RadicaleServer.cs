using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MailDesk.ProtocolTesting.Tls;

namespace MailDesk.ProtocolTesting.Dav;

/// <summary>Radicale 上的一個測試帳號。</summary>
/// <param name="UserName">使用者名稱（含 <c>@</c>，所以伺服器回傳的網址會跳脫成 <c>%40</c>）。</param>
/// <param name="Password">密碼。</param>
/// <param name="Principal">帳號的主體，也是它的首頁集合（https 網址）。</param>
public sealed record DavTestAccount(string UserName, string Password, Uri Principal);

/// <summary>
/// 以 Testcontainers 啟動的真實 CardDAV 與 CalDAV 伺服器（Radicale），前面以 <see cref="TlsRelay"/> 加上自簽憑證的 https：
/// 用戶端以 <see cref="CertificateSha256"/> 當作帳號放行的指紋。帳號以明文的 htpasswd 預先建立一批，
/// 每個測試以 <see cref="CreateAccount"/> 取得從未使用過的帳號，彼此不干擾。設定檔與資料都在容器的 tmpfs 中，不寫入主機。
/// </summary>
/// <remarks>
/// 實測的行為：<c>/.well-known/carddav</c> 與 <c>/.well-known/caldav</c> 以相對的 <c>Location: /</c> 回 301；
/// 每個帳號的主體就是它的通訊錄與行事曆首頁；同步報告支援初次與增量，刪除以 404 回報，無效的權杖回 403 加上
/// <c>valid-sync-token</c>；<c>If-None-Match: *</c> 與錯誤的 <c>If-Match</c> 回 412；同一個 <c>UID</c> 放到另一個名稱回 409 加上
/// <c>no-uid-conflict</c>；只宣告 vCard 3.0；沒有排程寄件匣。存入的 vCard 與 iCalendar 會被重新序列化
/// （屬性的順序改變，不認得的屬性與參數保留），所以讀回的內容不會逐字等於寫入的內容。
/// 內建的伺服器不能正確地重用連線，設定改用 cheroot。
/// </remarks>
public sealed class RadicaleServer : IAsyncDisposable
{
    /// <summary>映像以摘要釘選（Radicale 3.9.3）；升級時必須在新版本的容器中重新驗證上面記錄的行為。</summary>
    public const string Image = "tomsquest/docker-radicale@sha256:e94e2fb715e01455c0cde86efa3fb7d755251bcc515c9bef081579863aee6058";

    /// <summary>所有測試帳號共用的密碼。</summary>
    public const string Password = "maildesk-test";

    private const int ContainerPort = 5232;
    private const int AccountCount = 200;
    private const string ConfigPath = "/etc/radicale/config";
    private const string UsersPath = "/etc/radicale/users";
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);
    private static readonly HttpMethod PropFind = new("PROPFIND");
    private static readonly HttpMethod MkCol = new("MKCOL");
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace CardDav = "urn:ietf:params:xml:ns:carddav";
    private static readonly XNamespace CalDav = "urn:ietf:params:xml:ns:caldav";

    private readonly IContainer _container;
    private readonly X509Certificate2 _certificate;
    private readonly TlsRelay _relay;
    private readonly HttpClient _http;
    private int _accounts;

    private RadicaleServer(IContainer container, X509Certificate2 certificate, TlsRelay relay)
    {
        _container = container;
        _certificate = certificate;
        _relay = relay;
        BaseUri = new Uri(string.Create(CultureInfo.InvariantCulture, $"https://{relay.Host}:{relay.Port}/"));
        CertificateSha256 = TestCertificates.Sha256(certificate);
        byte[] expected = certificate.RawData;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                // 只接受這個伺服器自己的自簽憑證
                RemoteCertificateValidationCallback = (_, presented, _, _) => presented is not null && presented.GetRawCertData().AsSpan().SequenceEqual(expected),
            },
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    /// <summary>https 的根網址（<c>https://127.0.0.1:連接埠/</c>）。</summary>
    public Uri BaseUri { get; }

    /// <summary>伺服器憑證的 SHA-256 指紋（64 個小寫十六進位字元），當作帳號放行的憑證。</summary>
    public string CertificateSha256 { get; }

    /// <summary>
    /// 啟動容器與 TLS 中繼，等到可以實際以帳號存取為止。Docker 無法使用時擲出 <see cref="InvalidOperationException"/> 並說明原因。
    /// </summary>
    public static async Task<RadicaleServer> StartAsync(CancellationToken cancellationToken)
    {
        UseUnescapedDockerHostFromJavaProperties();
        IContainer container;
        try
        {
            container = new ContainerBuilder(Image)
                .WithResourceMapping(Encoding.UTF8.GetBytes(Configuration()), FilePath.Of(ConfigPath))
                .WithResourceMapping(Encoding.UTF8.GetBytes(Users()), FilePath.Of(UsersPath))
                .WithCommand("/venv/bin/radicale", "--config", ConfigPath)
                .WithPortBinding(ContainerPort, assignRandomHostPort: true)
                .WithCreateParameterModifier(parameters =>
                {
                    parameters.HostConfig ??= new HostConfig();

                    // 映像把設定與資料目錄宣告為 volume；改掛 tmpfs，資料只存在記憶體中，也不會留下匿名 volume。
                    // 設定檔放在其他位置（啟動前複製進去），所以設定目錄是空的 tmpfs 也沒關係
                    parameters.HostConfig.Tmpfs = new Dictionary<string, string>
                    {
                        ["/data"] = "rw,mode=1777",
                        ["/config"] = "rw,mode=1777",
                    };

                    // 伺服器以固定密碼接受明文登入，只對本機開放
                    foreach (PortBinding binding in parameters.HostConfig.PortBindings?.Values.SelectMany(b => b) ?? [])
                    {
                        binding.HostIP = "127.0.0.1";
                    }
                })
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Radicale server ready"))
                .Build();
        }
        catch (DockerUnavailableException ex)
        {
            throw DockerUnavailable(ex);
        }

        X509Certificate2? certificate = null;
        TlsRelay? relay = null;
        try
        {
            await container.StartAsync(cancellationToken);
            certificate = TestCertificates.CreateSelfSigned("dav.example.net", "127.0.0.1");
            relay = TlsRelay.Start(container.Hostname, container.GetMappedPublicPort(ContainerPort), certificate);
            var server = new RadicaleServer(container, certificate, relay);
            await server.WaitUntilReadyAsync(cancellationToken);
            return server;
        }
        catch (Exception ex)
        {
            if (relay is not null)
            {
                await relay.DisposeAsync();
            }

            certificate?.Dispose();
            await container.DisposeAsync();
            if (ex is DockerUnavailableException unavailable)
            {
                throw DockerUnavailable(unavailable);
            }

            throw;
        }
    }

    /// <summary>取得一個從未使用過的帳號；它的主體在第一次存取時由伺服器建立。</summary>
    public DavTestAccount CreateAccount()
    {
        int number = Interlocked.Increment(ref _accounts);
        if (number > AccountCount)
        {
            throw new InvalidOperationException($"All {AccountCount} test accounts of the DAV server are in use; raise the account count.");
        }

        string userName = UserName(number);
        return new DavTestAccount(userName, Password, new Uri(BaseUri, Uri.EscapeDataString(userName) + "/"));
    }

    /// <summary>以擴充的 MKCOL 在帳號的首頁建立一本通訊錄，回傳它的網址（以斜線結尾）。</summary>
    public Task<Uri> CreateAddressBookAsync(DavTestAccount account, string name, string displayName, string? description, CancellationToken cancellationToken)
    {
        var properties = new List<XElement>
        {
            new(Dav + "resourcetype", new XElement(Dav + "collection"), new XElement(CardDav + "addressbook")),
            new(Dav + "displayname", displayName),
        };
        if (description is not null)
        {
            properties.Add(new XElement(CardDav + "addressbook-description", description));
        }

        return CreateCollectionAsync(account, name, properties, cancellationToken);
    }

    /// <summary>以擴充的 MKCOL 在帳號的首頁建立一個只放事件的行事曆，回傳它的網址（以斜線結尾）。</summary>
    public Task<Uri> CreateCalendarAsync(DavTestAccount account, string name, string displayName, CancellationToken cancellationToken) =>
        CreateCollectionAsync(
            account,
            name,
            [
                new(Dav + "resourcetype", new XElement(Dav + "collection"), new XElement(CalDav + "calendar")),
                new(Dav + "displayname", displayName),
                new(CalDav + "supported-calendar-component-set", new XElement(CalDav + "comp", new XAttribute("name", "VEVENT"))),
            ],
            cancellationToken);

    /// <summary>放入或取代一個資源（vCard 或 iCalendar），不帶條件；回傳伺服器的 ETag。</summary>
    public async Task<string> PutAsync(DavTestAccount account, Uri resource, string content, string contentType, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Put, resource, account);
        request.Content = new StringContent(content, new UTF8Encoding(false));
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType + "; charset=utf-8");
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        Ensure(response, "PUT", HttpStatusCode.Created, HttpStatusCode.NoContent, HttpStatusCode.OK);
        return response.Headers.ETag?.ToString() ?? throw new InvalidOperationException("The DAV server returned no ETag for PUT.");
    }

    /// <summary>刪除一個資源，不帶條件。</summary>
    public async Task DeleteAsync(DavTestAccount account, Uri resource, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, resource, account);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        Ensure(response, "DELETE", HttpStatusCode.OK, HttpStatusCode.NoContent);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _relay.DisposeAsync();
        _certificate.Dispose();
        await _container.DisposeAsync();
    }

    private static string UserName(int number) => string.Create(CultureInfo.InvariantCulture, $"user{number}@example.com");

    private static string Configuration() =>
        """
        [server]
        hosts = 0.0.0.0:5232
        type = cheroot

        [auth]
        type = htpasswd
        htpasswd_filename = /etc/radicale/users
        htpasswd_encryption = plain
        delay = 0

        [rights]
        type = owner_only

        [storage]
        filesystem_folder = /data/collections

        """;

    /// <summary>明文的 htpasswd：只在測試的容器中使用的虛構帳號。</summary>
    private static string Users()
    {
        var users = new StringBuilder();
        for (int number = 0; number <= AccountCount; number++)
        {
            users.Append(UserName(number)).Append(':').Append(Password).Append('\n');
        }

        return users.ToString();
    }

    private async Task<Uri> CreateCollectionAsync(DavTestAccount account, string name, IEnumerable<XElement> properties, CancellationToken cancellationToken)
    {
        // 主體在帳號第一次存取時建立；先查一次目前使用者，確保首頁存在
        using (var probe = Request(PropFind, BaseUri, account))
        {
            probe.Headers.Add("Depth", "0");
            probe.Content = Xml(new XElement(Dav + "propfind", new XElement(Dav + "prop", new XElement(Dav + "current-user-principal"))));
            using HttpResponseMessage found = await _http.SendAsync(probe, cancellationToken);
            Ensure(found, "PROPFIND", HttpStatusCode.MultiStatus);
        }

        var collection = new Uri(account.Principal, Uri.EscapeDataString(name) + "/");
        using var request = Request(MkCol, collection, account);
        request.Content = Xml(new XElement(
            Dav + "mkcol",
            new XAttribute(XNamespace.Xmlns + "d", Dav.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "card", CardDav.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cal", CalDav.NamespaceName),
            new XElement(Dav + "set", new XElement(Dav + "prop", properties))));
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        Ensure(response, "MKCOL", HttpStatusCode.Created);
        return collection;
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri url, DavTestAccount account)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(account.UserName + ":" + account.Password)));
        return request;
    }

    private static ByteArrayContent Xml(XElement element)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(element.ToString(SaveOptions.DisableFormatting)));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/xml; charset=utf-8");
        return content;
    }

    private static void Ensure(HttpResponseMessage response, string method, params HttpStatusCode[] expected)
    {
        if (!expected.Contains(response.StatusCode))
        {
            throw new InvalidOperationException($"The DAV test server answered {(int)response.StatusCode} to {method}.");
        }
    }

    /// <summary>日誌出現就緒訊息之後，經由 TLS 中繼實際存取一次成功才算就緒；連線層面的錯誤在時限內重試。</summary>
    private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + StartupTimeout;
        var probeAccount = new DavTestAccount(UserName(0), Password, new Uri(BaseUri, Uri.EscapeDataString(UserName(0)) + "/"));
        while (true)
        {
            try
            {
                using var probe = Request(PropFind, BaseUri, probeAccount);
                probe.Headers.Add("Depth", "0");
                using HttpResponseMessage response = await _http.SendAsync(probe, cancellationToken);
                if (response.StatusCode == HttpStatusCode.MultiStatus)
                {
                    return;
                }
            }
            catch (HttpRequestException) when (DateTime.UtcNow < deadline)
            {
                // 連接埠對應尚未生效等
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException("The DAV test server did not become ready in time.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }
    }

    /// <summary>
    /// 同 IMAP 測試伺服器的處理：Testcontainers for Java 在使用者目錄的設定檔中寫入跳脫過的 Docker 端點，.NET 版無法讀取；
    /// 環境變數 DOCKER_HOST 尚未設定、而設定檔中的值帶有跳脫字元時，把還原後的值只設定給本行程，不修改使用者的設定檔。
    /// </summary>
    private static void UseUnescapedDockerHostFromJavaProperties()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return;
        }

        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".testcontainers.properties");
        if (!File.Exists(path))
        {
            return;
        }

        string? value = File.ReadLines(path)
            .Select(line => Regex.Match(line.Trim(), @"^docker\.host\s*[=:]\s*(?<value>.+)$"))
            .Where(match => match.Success)
            .Select(match => match.Groups["value"].Value)
            .LastOrDefault();
        if (value is null || !value.Contains('\\', StringComparison.Ordinal))
        {
            return;
        }

        string unescaped = Regex.Replace(value, @"\\(.)", "$1");
        const string javaPipePrefix = "npipe:////";
        if (unescaped.StartsWith(javaPipePrefix, StringComparison.Ordinal))
        {
            unescaped = "npipe://" + unescaped[javaPipePrefix.Length..];
        }

        Environment.SetEnvironmentVariable("DOCKER_HOST", unescaped);
    }

    private static InvalidOperationException DockerUnavailable(Exception inner) =>
        new(
            "Docker is not available, so the DAV test server cannot be started. "
            + "The protocol integration tests need a running Docker engine with Linux containers; start Docker and run the tests again. "
            + $"Details: {inner.Message}",
            inner);
}
