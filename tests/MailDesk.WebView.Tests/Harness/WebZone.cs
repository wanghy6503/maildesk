using System.Text.Json;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 一個信任區：自己的 WebView2 環境與使用者資料夾、自己的請求層政策、自己的橋接訊息與 DevTools 連線。
/// 閱讀頁與編輯器各一個，彼此不共用儲存、Cookie 或橋接。
/// </summary>
public sealed class WebZone : IAsyncDisposable
{
    private WebZone(string name, WebViewHost host, RequestPolicy policy, SecurityLog log, BridgeInbox inbox, DevTools devTools)
    {
        Name = name;
        Host = host;
        Policy = policy;
        Log = log;
        Inbox = inbox;
        DevTools = devTools;
    }

    public string Name { get; }

    public WebViewHost Host { get; }

    public RequestPolicy Policy { get; }

    public SecurityLog Log { get; }

    public BridgeInbox Inbox { get; }

    public DevTools DevTools { get; }

    public string Origin => Policy.Origin;

    internal static async Task<WebZone> CreateAsync(
        string name,
        string origin,
        string userDataFolder,
        string browserArguments,
        HttpClient remoteClient,
        string testServerThumbprint,
        Func<string, bool> isAllowedFrameNavigation)
    {
        string assets = WebAssets.GetZoneDirectory(name);
        WebViewHost host = await WebViewHost.StartAsync(name, userDataFolder, browserArguments);
        var log = new SecurityLog();
        var policy = new RequestPolicy(origin, assets, log, remoteClient, isAllowedFrameNavigation);
        var inbox = new BridgeInbox(origin);
        var devTools = new DevTools(host);
        await host.InvokeAsync(async () =>
        {
            policy.Attach(host.CoreWebView2, host.Environment);
            inbox.Attach(host.CoreWebView2);
            // 僅供測試：瀏覽器只信任本機假遠端伺服器在這次執行產生的憑證。
            // 這讓任何漏出防護的請求完整抵達監聽器並留下請求紀錄，而不是在 TLS 握手時就失敗而看不見。
            host.CoreWebView2.ServerCertificateErrorDetected += (_, args) =>
            {
                using System.Security.Cryptography.X509Certificates.X509Certificate2 certificate = args.ServerCertificate.ToX509Certificate2();
                args.Action = string.Equals(certificate.Thumbprint, testServerThumbprint, StringComparison.OrdinalIgnoreCase)
                    ? Microsoft.Web.WebView2.Core.CoreWebView2ServerCertificateErrorAction.AlwaysAllow
                    : Microsoft.Web.WebView2.Core.CoreWebView2ServerCertificateErrorAction.Cancel;
            };
            await devTools.EnableAsync();
        });
        return new WebZone(name, host, policy, log, inbox, devTools);
    }

    /// <summary>載入受信任頁面並等待它回報就緒；每次呼叫都是全新的文件與工作階段。</summary>
    public async Task LoadPageAsync(string session)
    {
        string uri = $"{Origin}/index.html?session={session}";
        Inbox.Clear();
        Policy.ExpectNavigation(uri);
        await Host.Invoke(() => Host.CoreWebView2.Navigate(uri));
        await Inbox.WaitForAsync(message => BridgeInbox.IsType(message, "ready"), $"the {Name} page to report ready");
    }

    public void ResetEvidence(RemoteServer remote)
    {
        Policy.ResetMessageState();
        Log.Clear();
        DevTools.ClearConsole();
        Inbox.Clear();
        remote.Reset();
    }

    public Task<string> ExecuteScriptAsync(string script) =>
        Host.InvokeAsync(() => Host.CoreWebView2.ExecuteScriptAsync(script));

    /// <summary>在頁面中執行運算式並把結果（JSON）解析回來。</summary>
    public async Task<JsonElement> EvaluateAsync(string expression)
    {
        string json = await ExecuteScriptAsync(expression);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public Task PostJsonAsync(string json) => Host.Invoke(() => Host.CoreWebView2.PostWebMessageAsJson(json));

    public Task PostAsync(object message) => PostJsonAsync(JsonSerializer.Serialize(message));

    public Task<string> DocumentTitleAsync() => Host.Invoke(() => Host.CoreWebView2.DocumentTitle);

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
