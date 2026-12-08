using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.Desktop.Updates;
using Velopack;
using Velopack.Locators;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 更新檢查實際送出的請求。以本機回送位址上的假伺服器記錄網址、查詢字串與標頭，
/// 確認請求不帶使用者、裝置或安裝的識別碼，也不帶 Cookie。不連線到任何真實的服務。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class UpdateFeedRequestTests
{
    /// <summary>可能代表使用者、裝置或安裝的參數名稱；出現任何一個就是追蹤。</summary>
    private static readonly string[] ForbiddenQueryNames =
    [
        "id", "uid", "userid", "user", "guid", "installid", "install", "machine", "machineid",
        "device", "deviceid", "client", "clientid", "session", "sessionid", "staged", "stagedid",
        "stageduserid", "rollout", "token", "email", "name", "hwid", "fingerprint",
    ];

    /// <summary>可能帶出身分的標頭。</summary>
    private static readonly string[] ForbiddenHeaders =
    [
        "cookie", "authorization", "x-user-id", "x-device-id", "x-install-id", "x-client-id", "from",
    ];

    [Fact]
    public async Task Checking_for_updates_sends_one_request_that_carries_no_identifier_and_no_cookie()
    {
        await using FeedServer server = new();
        VelopackUpdateBackend backend = Backend(server, out string packages);
        try
        {
            string? version = await backend.CheckAsync(TestContext.Current.CancellationToken);

            Assert.Equal("9.9.9", version);
            ReceivedRequest request = Assert.Single(server.Requests);

            // 查詢字串只說明這台電腦要哪一種安裝檔，不說明它是誰
            Assert.All(
                request.Query.Keys,
                name => Assert.False(
                    ForbiddenQueryNames.Contains(name.ToLowerInvariant(), StringComparer.Ordinal),
                    $"the request carried a '{name}' query parameter"));
            Assert.Equal(["arch", "os", "rid"], request.Query.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("win-x64", request.Query["rid"]);

            Assert.All(
                ForbiddenHeaders,
                header => Assert.False(request.Headers.ContainsKey(header), $"the request carried a '{header}' header"));

            // 唯一表明身分的標頭是產品與版本，不含任何識別碼
            Assert.Equal("Velopack/1.2.161", request.Header("user-agent"));
            Assert.False(request.RawUrl.Contains('@', StringComparison.Ordinal), "the request url carried an address");
        }
        finally
        {
            Directory.Delete(packages, recursive: true);
        }
    }

    /// <summary>
    /// 安裝過的應用程式在套件資料夾中有目前版本的完整套件，框架會把它的資訊帶給更新來源。
    /// 帶出的只有套件的識別碼（產品名稱，所有安裝都一樣）與目前的版本，仍然沒有使用者、裝置或安裝的識別碼。
    /// </summary>
    [Fact]
    public async Task An_installed_copy_with_a_local_package_adds_only_the_product_name_and_its_version()
    {
        await using FeedServer server = new();
        string packages = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(packages);
        try
        {
            VelopackAsset installed = new()
            {
                PackageId = "MailDesk.App",
                Version = SemanticVersion.Parse("1.0.0"),
                Type = VelopackAssetType.Full,
                FileName = "MailDesk.App-1.0.0-full.nupkg",
            };
            VelopackUpdateBackend backend = new(
                server.BaseUri,
                new TestVelopackLocator("MailDesk.App", "1.0.0", packages, null, null, null, null, null, installed, Path.Combine(packages, "MailDesk.exe")));

            await backend.CheckAsync(TestContext.Current.CancellationToken);

            ReceivedRequest request = Assert.Single(server.Requests);
            Assert.Equal(["arch", "id", "localVersion", "os", "rid"], request.Query.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("MailDesk.App", request.Query["id"]);
            Assert.Equal("1.0.0", request.Query["localVersion"]);
            Assert.All(
                ForbiddenHeaders,
                header => Assert.False(request.Headers.ContainsKey(header), $"the request carried a '{header}' header"));
        }
        finally
        {
            Directory.Delete(packages, recursive: true);
        }
    }

    /// <summary>每次檢查送出的請求都一樣：沒有隨著次數累積、也沒有隨機產生的識別碼。</summary>
    [Fact]
    public async Task Repeated_checks_send_the_same_request_every_time()
    {
        await using FeedServer server = new();
        VelopackUpdateBackend backend = Backend(server, out string packages);
        try
        {
            await backend.CheckAsync(TestContext.Current.CancellationToken);
            await backend.CheckAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, server.Requests.Count);
            Assert.Single(server.Requests.Select(request => request.RawUrl).Distinct(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(packages, recursive: true);
        }
    }

    /// <summary>更新來源未設定時完全不連線，也沒有更新功能。</summary>
    [Fact]
    public async Task A_build_without_an_update_source_never_connects()
    {
        await using FeedServer server = new();
        VelopackUpdateBackend backend = new(feedUrl: null);

        Assert.False(backend.IsAvailable);
        Assert.Null(await backend.CheckAsync(TestContext.Current.CancellationToken));
        Assert.Empty(server.Requests);
    }

    /// <summary>這份建置的組件中繼資料沒有更新來源，所以開發建置不會檢查更新。</summary>
    [Fact]
    public void A_development_build_has_no_update_source()
    {
        Assert.Null(UpdateFeed.ForCurrentApplication());
    }

    private static VelopackUpdateBackend Backend(FeedServer server, out string packagesDirectory)
    {
        packagesDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(packagesDirectory);
        return new VelopackUpdateBackend(
            server.BaseUri,
            new TestVelopackLocator("MailDesk.App", "1.0.0", packagesDirectory, null));
    }

    /// <summary>假伺服器收到的一個請求。</summary>
    private sealed record ReceivedRequest(
        string RawUrl,
        IReadOnlyDictionary<string, string> Query,
        IReadOnlyDictionary<string, string> Headers)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
    }

    /// <summary>
    /// 只綁定 127.0.0.1 的最小 HTTP/1.1 伺服器，對每個請求回一份版本清單並記錄請求的內容。
    /// 標頭的名稱一律轉成小寫，比對時不必在意大小寫。
    /// </summary>
    private sealed class FeedServer : IAsyncDisposable
    {
        private const string Feed = """
            {"Assets":[{"PackageId":"MailDesk.App","Version":"9.9.9","Type":"Full","FileName":"MailDesk.App-9.9.9-full.nupkg","SHA1":"0000000000000000000000000000000000000000","SHA256":"0000000000000000000000000000000000000000000000000000000000000000","Size":1024}]}
            """;

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stopping = new();
        private readonly ConcurrentQueue<ReceivedRequest> _requests = new();
        private readonly Task _acceptLoop;

        public FeedServer()
        {
            _listener.Start();
            BaseUri = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/";
            _acceptLoop = AcceptLoopAsync();
        }

        public string BaseUri { get; }

        public IReadOnlyList<ReceivedRequest> Requests => [.. _requests];

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            _listener.Stop();
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }

            _stopping.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stopping.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stopping.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    await HandleAsync(client);
                }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using NetworkStream stream = client.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
            string? requestLine = await reader.ReadLineAsync(_stopping.Token);
            if (requestLine is null)
            {
                return;
            }

            Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadLineAsync(_stopping.Token) is { Length: > 0 } line)
            {
                int colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
                }
            }

            string target = requestLine.Split(' ') is [_, string path, ..] ? path : "/";
            _requests.Enqueue(new ReceivedRequest(target, ParseQuery(target), headers));

            byte[] body = Encoding.UTF8.GetBytes(Feed);
            byte[] response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, _stopping.Token);
            await stream.WriteAsync(body, _stopping.Token);
            await stream.FlushAsync(_stopping.Token);
        }

        private static Dictionary<string, string> ParseQuery(string target)
        {
            Dictionary<string, string> query = new(StringComparer.OrdinalIgnoreCase);
            int mark = target.IndexOf('?', StringComparison.Ordinal);
            if (mark < 0)
            {
                return query;
            }

            foreach (string pair in target[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                query[equals < 0 ? pair : pair[..equals]] = equals < 0 ? string.Empty : WebUtility.UrlDecode(pair[(equals + 1)..]);
            }

            return query;
        }
    }
}
