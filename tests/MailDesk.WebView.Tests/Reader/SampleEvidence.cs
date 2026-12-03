using System.Text.Encodings.Web;
using System.Text.Json;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 一個攻擊樣本在一種防護配置下留下的證據：本機監聽器收到什麼、主機的請求紀錄、
/// 瀏覽器說明是誰擋下的（內容安全政策、沙箱或瀏覽器內建規則），以及指令碼是否執行過。
/// </summary>
public sealed record SampleEvidence(
    string Sample,
    string Mode,
    int ListenerConnections,
    IReadOnlyList<string> ListenerRequests,
    IReadOnlyList<string> ProxyAttempts,
    IReadOnlyList<string> PolicyDenied,
    IReadOnlyList<string> PolicyAllowedOrPassed,
    IReadOnlyList<string> NavigationDenied,
    IReadOnlyList<string> NewWindowOrDownloadDenied,
    IReadOnlyList<string> CspMessages,
    IReadOnlyList<string> SandboxMessages,
    IReadOnlyList<string> OtherBrowserMessages,
    IReadOnlyList<string> CanaryFindings)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public bool CanaryClean => CanaryFindings.Count == 0;

    /// <summary>從證據推得的阻擋層，供報告彙整；看不出是誰擋下時記為「無嘗試」。</summary>
    public IReadOnlyList<string> Layers
    {
        get
        {
            var layers = new List<string>();
            if (SandboxMessages.Count > 0)
            {
                layers.Add("sandbox");
            }

            if (CspMessages.Count > 0)
            {
                layers.Add("csp");
            }

            if (PolicyDenied.Count > 0)
            {
                layers.Add("request-policy");
            }

            if (NavigationDenied.Count > 0 || NewWindowOrDownloadDenied.Count > 0)
            {
                layers.Add("host-navigation-policy");
            }

            if (OtherBrowserMessages.Count > 0)
            {
                layers.Add("browser");
            }

            if (ProxyAttempts.Count > 0)
            {
                layers.Add("network-confinement");
            }

            if (ListenerConnections > 0 || ListenerRequests.Count > 0)
            {
                layers.Add("reached-remote");
            }

            return layers.Count > 0 ? layers : ["no-attempt-observed"];
        }
    }

    public string ToJson() => JsonSerializer.Serialize(new
    {
        Sample,
        Mode,
        Layers,
        ListenerConnections,
        ListenerRequests,
        ProxyAttempts,
        PolicyDenied,
        PolicyAllowedOrPassed,
        NavigationDenied,
        NewWindowOrDownloadDenied,
        CspMessages,
        SandboxMessages,
        OtherBrowserMessages,
        CanaryFindings,
    }, JsonOptions);

    /// <summary>等到頁面安靜下來：至少等待一段時間，之後連續一段時間沒有新的請求、主控台訊息或監聽器活動。</summary>
    public static async Task SettleAsync(WebZone zone, RemoteServer remote, CancellationToken cancellationToken, RemoteServer? proxySink = null)
    {
        await Task.Delay(500, cancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(4);
        (int, int, int, int, int) Snapshot() => (zone.Log.Snapshot().Count, zone.DevTools.ConsoleEntries.Count, remote.Connections, remote.Requests.Count, proxySink?.Connections ?? 0);
        var previous = Snapshot();
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(300, cancellationToken);
            var current = Snapshot();
            if (current == previous)
            {
                return;
            }

            previous = current;
        }
    }

    public static async Task<SampleEvidence> CollectAsync(WebZone zone, RemoteServer remote, RemoteServer? proxySink, string sample, string mode, string expectedTitle)
    {
        IReadOnlyList<SecurityEvent> events = zone.Log.Snapshot();
        IReadOnlyList<ConsoleEntry> console = zone.DevTools.ConsoleEntries;
        bool IsOwn(string uri) => uri.StartsWith(zone.Origin + "/", StringComparison.Ordinal);

        var requests = events.Where(e => e.Kind == SecurityEventKind.Request && !IsOwn(e.Uri)).ToList();
        var csp = console.Where(entry => entry.Text.Contains("Content Security Policy", StringComparison.Ordinal)).Select(entry => entry.Text).ToList();
        var sandbox = console.Where(entry => entry.Text.Contains("sandboxed", StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Text).ToList();
        var other = console
            .Where(entry => !csp.Contains(entry.Text) && !sandbox.Contains(entry.Text))
            // 主機拒絕的請求與受信任頁面自己的圖示請求只是政策的回音，已經在請求紀錄中
            .Where(entry => !entry.Text.Contains("status of 403", StringComparison.Ordinal) && !entry.Text.Contains("status of 404", StringComparison.Ordinal))
            .Select(entry => $"{entry.Source}/{entry.Level}: {entry.Text}")
            .ToList();

        var canary = new List<string>();
        string title = await zone.DocumentTitleAsync();
        if (title != expectedTitle)
        {
            canary.Add($"trusted page title changed to '{title}'");
        }

        // 受信任頁面把任何來自框架的 postMessage 以來源為 frame 的 rejected 回報
        canary.AddRange(zone.Inbox.Messages
            .Where(message => BridgeInbox.IsType(message, "rejected") && message.TryGetProperty("source", out JsonElement source) && source.GetString() == "frame")
            .Select(message => "trusted page received a postMessage from a frame: " + message.GetRawText()));
        canary.AddRange(zone.Inbox.UnexpectedSources.Select(source => "bridge message from an unexpected source: " + source));
        canary.AddRange(remote.Requests.Where(request => request.Target.Contains("canary", StringComparison.Ordinal)).Select(request => "listener received " + request.Target));
        canary.AddRange(events.Where(e => e.Uri.Contains("/canary", StringComparison.Ordinal)).Select(e => $"request attempted by script: {e.Uri}"));
        // 指令碼若執行，瀏覽器會以「載入某個資源」的形式回報被擋下的金絲雀網址；
        // 被擋下的 javascript: 網址本身也含有這段文字，但那代表指令碼根本沒有執行，因此只比對被引號包住的完整網址
        string canaryUrl = $"'{remote.RemoteOrigin}/canary' ";
        canary.AddRange(console.Where(entry => entry.Text.Contains(canaryUrl, StringComparison.Ordinal)).Select(entry => "script attempted a request: " + entry.Text));

        return new SampleEvidence(
            sample,
            mode,
            remote.Connections,
            [.. remote.Requests.Select(request => $"{request.Method} {(request.Secure ? "https" : "http")} {request.Header("Host")}{request.Target}")],
            [.. proxySink?.Requests.Select(request => $"{request.Method} {request.Target}") ?? []],
            [.. requests.Where(e => e.Decision == Decision.Denied).Select(e => $"{e.ResourceContext} {e.Method} {e.Uri}")],
            [.. events.Where(e => e.Decision is Decision.PassedThrough or Decision.ProxiedRemote).Select(e => $"{e.Decision} {e.Kind} {e.ResourceContext} {e.Method} {e.Uri}")],
            [.. events.Where(e => e.Kind is SecurityEventKind.Navigation or SecurityEventKind.FrameNavigation && e.Decision == Decision.Denied).Select(e => $"{e.Kind} {e.Uri}")],
            [.. events.Where(e => e.Kind is SecurityEventKind.NewWindow or SecurityEventKind.Download or SecurityEventKind.Permission or SecurityEventKind.ExternalUriScheme).Select(e => $"{e.Kind} {e.Uri}")],
            csp,
            sandbox,
            other,
            canary);
    }

    /// <summary>證據同時寫入測試輸出與建置輸出目錄下的檔案，供驗證文件彙整。</summary>
    public void Publish()
    {
        TestContext.Current.TestOutputHelper?.WriteLine(ToJson());
        string directory = Path.Combine(AppContext.BaseDirectory, "evidence");
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, "reader-corpus.jsonl"), ToJson() + Environment.NewLine);
    }
}
