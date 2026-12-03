using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 整個測試執行共用的環境：本機假遠端伺服器，以及閱讀頁與編輯器兩個信任區。
/// 每個信任區使用這次執行專屬的暫存使用者資料夾，結束時關閉並刪除，
/// 並確認這次執行啟動的 WebView2 程序全部結束、沒有留下任何資料夾。
/// </summary>
public sealed class WebViewTestRun : IAsyncLifetime
{
    public const string ReaderOrigin = "https://reader.maildesk.example";
    public const string EditorOrigin = "https://editor.maildesk.example";

    /// <summary>
    /// 閱讀區的產品設定：沙箱框架留在受信任頁面的程序內。
    /// 這個執行階段把沒有同源權限的沙箱框架移到獨立程序後，那些框架發出的請求不會觸發 WebResourceRequested，
    /// 請求層政策就完全看不到郵件內容的請求（有測試記錄這個行為）。
    /// </summary>
    public const string ReaderDisabledFeature = "IsolateSandboxedIframes";

    private string? _root;
    private HttpClient? _remoteClient;
    private RemoteServer? _remote;
    private RemoteServer? _proxySink;
    private WebZone? _reader;
    private WebZone? _confinedReader;
    private WebZone? _isolatedConfinedReader;
    private WebZone? _editor;

    public RemoteServer Remote => _remote ?? throw new InvalidOperationException("The test run has not been initialized.");

    /// <summary>扮演黑洞代理伺服器的本機監聽器：記錄瀏覽器試圖建立的每一條連線，但不轉送任何東西。</summary>
    public RemoteServer ProxySink => _proxySink ?? throw new InvalidOperationException("The test run has not been initialized.");

    public WebZone Reader => _reader ?? throw new InvalidOperationException("The test run has not been initialized.");

    /// <summary>同樣的閱讀區，再加上黑洞代理伺服器：瀏覽器本身完全不能對外連線，所有內容只能由主機提供。</summary>
    public WebZone ConfinedReader => _confinedReader ?? throw new InvalidOperationException("The test run has not been initialized.");

    public WebZone Editor => _editor ?? throw new InvalidOperationException("The test run has not been initialized.");

    /// <summary>
    /// 保留瀏覽器預設程序配置（沙箱框架在獨立程序）並加上黑洞代理伺服器的閱讀區，用來與產品設定比較郵件框架的程序配置。
    /// 只有那些比較測試需要它，所以第一次使用時才建立；測試依序執行，不需要同步。與其他信任區一起釋放並檢查清理結果。
    /// </summary>
    public async Task<WebZone> GetIsolatedConfinedReaderAsync() =>
        _isolatedConfinedReader ??= await CreateReaderZoneAsync("reader-isolated-confined", isolateSandboxedFrames: true, blackHoleProxy: true);

    private string Root => _root ?? throw new InvalidOperationException("The test run has not been initialized.");

    public async ValueTask InitializeAsync()
    {
        // 先確認網頁資產已建置，缺少時直接以建置指示失敗，而不是啟動瀏覽器後才逾時
        WebAssets.GetZoneDirectory("reader");
        WebAssets.GetZoneDirectory("editor");

        _remote = new RemoteServer();
        _proxySink = new RemoteServer();
        _root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        _remoteClient = CreateRemoteClient(_remote);

        _reader = await CreateReaderZoneAsync("reader");
        _confinedReader = await CreateReaderZoneAsync("reader-confined", blackHoleProxy: true);
        _editor = await WebZone.CreateAsync("editor", EditorOrigin, Path.Combine(Root, "editor"), BrowserArguments([], proxy: null),
            _remoteClient, _remote.CertificateThumbprint, _ => false);
    }

    /// <summary>
    /// 建立一個閱讀區；使用者資料夾在這次執行的暫存目錄下，釋放時即被刪除。
    /// 額外建立的閱讀區由呼叫端負責釋放，用來比較不同的程序與網路配置。
    /// </summary>
    /// <param name="name">使用者資料夾名稱。</param>
    /// <param name="isolateSandboxedFrames">是否讓沙箱框架使用獨立程序（瀏覽器預設值）。</param>
    /// <param name="blackHoleProxy">是否把瀏覽器所有對外連線都導向黑洞代理伺服器。</param>
    public Task<WebZone> CreateReaderZoneAsync(string name, bool isolateSandboxedFrames = false, bool blackHoleProxy = false) =>
        WebZone.CreateAsync(
            "reader",
            ReaderOrigin,
            Path.Combine(Root, name),
            BrowserArguments(isolateSandboxedFrames ? [] : [ReaderDisabledFeature], blackHoleProxy ? $"http://127.0.0.1:{ProxySink.Port}" : null),
            _remoteClient ?? throw new InvalidOperationException("The test run has not been initialized."),
            Remote.CertificateThumbprint,
            uri => uri == "about:srcdoc");

    public async ValueTask DisposeAsync()
    {
        var problems = new List<string>();
        foreach (WebZone? zone in new[] { _reader, _confinedReader, _isolatedConfinedReader, _editor })
        {
            if (zone is null)
            {
                continue;
            }

            await zone.DisposeAsync();
            problems.AddRange(CleanupProblems(zone));
        }

        foreach (RemoteServer? server in new[] { _remote, _proxySink })
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
        }

        _remoteClient?.Dispose();
        if (_root is not null && Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: false);
            }
            catch (IOException exception)
            {
                problems.Add($"temporary folder could not be deleted: {_root} ({exception.Message})");
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("WebView test cleanup failed: " + string.Join("; ", problems));
        }
    }

    /// <summary>信任區釋放後仍在執行的程序或仍存在的使用者資料夾。</summary>
    public static IReadOnlyList<string> CleanupProblems(WebZone zone)
    {
        var problems = new List<string>();
        IReadOnlyList<int> leftovers = zone.Host.RunningTrackedProcesses();
        if (leftovers.Count > 0)
        {
            problems.Add($"{zone.Name}: WebView2 processes still running: {string.Join(", ", leftovers)}");
        }

        if (Directory.Exists(zone.Host.UserDataFolder))
        {
            problems.Add($"{zone.Name}: user data folder was not deleted: {zone.Host.UserDataFolder}");
        }

        return problems;
    }

    /// <summary>
    /// 組出瀏覽器參數。除了呼叫端指定要關閉的產品功能與代理伺服器外，其餘都是僅供測試的參數，確保沒有任何請求離開本機：
    /// 兩個保留網域對應到本機監聽器，其他名稱一律解析失敗，並關閉背景網路活動。
    /// 產品的防護不依賴這些參數；它們只是讓漏網的請求被本機監聽器看見，而不是送到真實網路。
    /// 另外關閉遮蔽偵測與背景節流，讓不可見的離屏頁面照常排版與執行計時器。
    /// 同一個開關出現兩次時只有最後一個生效，因此要關閉的功能合併成一個清單。
    /// 黑洞代理伺服器連本機位址也不例外（瀏覽器預設讓本機位址繞過代理）。
    /// </summary>
    private static string BrowserArguments(IReadOnlyList<string> disabledProductFeatures, string? proxy) => string.Join(' ',
        proxy is null ? "--no-proxy-server" : $"--proxy-server=\"{proxy}\" --proxy-bypass-list=\"<-loopback>\"",
        "--host-resolver-rules=\"MAP remote.example.com 127.0.0.1, MAP tracker.example.net 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost\"",
        "--disable-background-networking",
        "--disable-component-update",
        "--disable-domain-reliability",
        "--disable-renderer-backgrounding",
        "--disable-background-timer-throttling",
        "--disable-backgrounding-occluded-windows",
        "--disable-features=" + string.Join(',', ["CalculateNativeWinOcclusion", .. disabledProductFeatures]));

    /// <summary>
    /// 主機代為取得遠端資源用的用戶端：不保存也不送出 Cookie、不跟隨轉址、不經過代理伺服器。
    /// 測試中所有連線都導向本機監聽器（保留網域不會真的被解析），並只信任監聽器自己產生的憑證；
    /// 產品會使用一般的名稱解析與憑證驗證。
    /// </summary>
    private static HttpClient CreateRemoteClient(RemoteServer remote)
    {
        string thumbprint = remote.CertificateThumbprint;
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && string.Equals(certificate.GetCertHashString(), thumbprint, StringComparison.OrdinalIgnoreCase),
            },
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, remote.Port), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    }
}
