using System.Text.Json;
using MailDesk.Desktop.Reading;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Reader;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 閱讀主機的請求政策在真實 WebView2 中的實測：資產的提供與拒絕、回應標頭、受信任頁面的內容安全政策來自回應標頭，
/// 郵件框架不發出任何請求，以及黑洞讓任何連線都到不了遠端伺服器。
/// </summary>
public sealed class ReaderRequestTests
{
    private const string Evidence = "reader-host.jsonl";

    [Fact]
    public Task The_page_assets_are_served_with_the_protective_headers_and_the_page_policy() => ReaderWindow.RunAsync(async w =>
    {
        ServedRequest page = w.Requests.Single(request => request.Uri.StartsWith($"{ReaderBrowser.Origin}/index.html?session=", StringComparison.Ordinal));
        ServedRequest script = w.Requests.Single(request => request.Uri == $"{ReaderBrowser.Origin}/page.js");
        ServedRequest style = w.Requests.Single(request => request.Uri == $"{ReaderBrowser.Origin}/page.css");

        EvidenceFile.Append(Evidence, new { check = "asset headers", page, script, style });
        Assert.All([page, script, style], request =>
        {
            Assert.Equal(200, request.Status);
            Assert.Equal("nosniff", request.Headers["X-Content-Type-Options"]);
            Assert.Equal("no-store", request.Headers["Cache-Control"]);
            Assert.Equal("no-referrer", request.Headers["Referrer-Policy"]);
        });
        Assert.Equal("text/html; charset=utf-8", page.Headers["Content-Type"]);
        Assert.Equal(ReaderBrowser.TrustedPageContentSecurityPolicy, page.Headers["Content-Security-Policy"]);
        Assert.Equal("text/javascript; charset=utf-8", script.Headers["Content-Type"]);
        Assert.False(script.Headers.ContainsKey("Content-Security-Policy"));
        Assert.Contains(w.Page.Session!, page.Uri, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_trusted_page_policy_from_the_response_header_is_enforced() => ReaderWindow.RunAsync(async w =>
    {
        // 測試頁沒有宣告自己的政策；行內指令碼沒有執行，代表回應標頭的政策生效
        string inline = await w.EvaluateAsync("typeof window.inlineRan");
        string external = await w.EvaluateAsync("typeof window.chrome.webview");

        EvidenceFile.Append(Evidence, new { check = "page policy from header", inline, external });
        Assert.Equal("\"undefined\"", inline);
        Assert.Equal("\"object\"", external);
    });

    [Fact]
    public Task Requests_other_than_the_page_assets_are_refused_with_403() => ReaderWindow.RunAsync(async w =>
    {
        string remote = $"{w.Remote.RemoteOrigin}/pixel.gif";
        (string Url, string Method, int Status)[] probes =
        [
            ($"{ReaderBrowser.Origin}/page.css", "GET", 200),
            ($"{ReaderBrowser.Origin}/nested/data.json", "GET", 200),
            ($"{ReaderBrowser.Origin}/page.css", "POST", 403),
            ($"{ReaderBrowser.Origin}/page.css", "PUT", 403),
            ($"{ReaderBrowser.Origin}/missing.js", "GET", 403),
            ($"{ReaderBrowser.Origin}/notes.txt", "GET", 403),
            ($"{ReaderBrowser.Origin}/..%5C{TestTrustedPage.OutsideFileName}", "GET", 403),
            ($"{ReaderBrowser.Origin}/nested/..%2F..%2F{TestTrustedPage.OutsideFileName}", "GET", 403),
            ($"{ReaderBrowser.Origin}/%2e%2e/{TestTrustedPage.OutsideFileName}", "GET", 403),
            ($"https://other.maildesk.invalid/page.css", "GET", 403),

            ($"https://{ReaderBrowser.HostName}:8443/page.css", "GET", 403),
            (remote, "GET", 403),
        ];

        string json = JsonSerializer.Serialize(probes.Select(probe => new { url = probe.Url, method = probe.Method }));
        await w.EvaluateAsync($"window.probeResults = null; const worker = new Worker('./probe-worker.js'); worker.onmessage = (e) => window.probeResults = e.data; worker.postMessage({json});");
        await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("window.probeResults !== null") == "true", "the probes finish");
        string pageResults = await w.EvaluateAsync("JSON.stringify(window.probeResults)");

        var observed = probes.Select(probe => (probe.Url, probe.Method, Observed: StatusOf(w, probe.Url, probe.Method), probe.Status)).ToList();
        EvidenceFile.Append(Evidence, new
        {
            check = "requests refused",
            observed = observed.Select(entry => new { entry.Url, entry.Method, entry.Observed, expected = entry.Status }),
            pageResults,
            remoteRequests = w.Remote.Requests.Count,
            remoteConnections = w.Remote.Connections,
        });
        Assert.All(observed, entry => Assert.True(entry.Observed == entry.Status, $"{entry.Method} {entry.Url}: {entry.Observed}, expected {entry.Status}"));
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
    });

    [Fact]
    public Task The_built_reader_page_is_served_and_reports_ready() => ReaderWindow.RunAsync(
        async w =>
        {
            ServedRequest[] served = [.. w.Requests.Where(request => request.Uri.StartsWith(ReaderBrowser.Origin, StringComparison.Ordinal) && !request.Uri.EndsWith("/favicon.ico", StringComparison.Ordinal))];

            EvidenceFile.Append(Evidence, new { check = "built reader page", served = served.Select(request => new { request.Uri, request.Status }) });
            Assert.True(w.Page.IsReady);
            Assert.Contains(served, request => request.Uri.Contains("/assets/", StringComparison.Ordinal) && request.Uri.EndsWith(".js", StringComparison.Ordinal));
            Assert.All(served, request => Assert.Equal(200, request.Status));
            await Task.CompletedTask;
        },
        assets: _ => Path.Combine(AppContext.BaseDirectory, "web", "reader"));

    [Fact]
    public Task Mail_frames_make_no_requests_and_no_connection_reaches_the_remote_server() => ReaderWindow.RunAsync(async w =>
    {
        string[] samples = [.. AttackCorpus.Names.Where(name => name != AttackCorpus.LargeDocument)];
        int before = w.Requests.Count;
        await w.ShowAsync([.. samples.Select((name, index) => ($"m{index}", AttackCorpus.Render(name, w.Remote), 120))]);

        // 預先連線這類行為發生在框架載入之後，再等一下讓它們都發生
        await Task.Delay(2000);
        // 瀏覽器對最上層頁面自己的圖示請求不是郵件框架發出的，時間點也不固定（被主機以 403 拒絕）；
        // 郵件中指向其他位址的圖示仍由下方遠端零請求、零連線的斷言檢查
        string hostIcon = ReaderBrowser.Origin + "/favicon.ico";
        ServedRequest[] afterShow = [.. w.Requests.Skip(before).Where(request => request.Uri != hostIcon)];
        string title = await w.EvaluateAsync("document.title");

        EvidenceFile.Append(Evidence, new
        {
            check = "mail frames make no requests",
            samples = samples.Length,
            requestsAfterShow = afterShow.Select(request => new { request.Uri, request.Status }),
            remoteRequests = w.Remote.Requests.Count,
            remoteConnections = w.Remote.Connections,
            blackHoleConnections = w.BlackHole.AcceptedConnections,
            cancelledFrameNavigations = w.Decisions.Count(decision => decision.Kind == "frame-navigation" && decision.Decision == "cancelled"),
            title,
        });
        Assert.Empty(afterShow);
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
        Assert.True(w.BlackHole.AcceptedConnections > 0, "No connection reached the black hole; the speculative connections were expected to be attempted there.");
        Assert.Equal("\"reader host test page\"", title);
        Assert.DoesNotContain(w.Decisions, decision => decision.Kind == "frame-navigation" && decision.Decision == "allowed" && !decision.Uri.StartsWith("about:", StringComparison.Ordinal));
    });

    private static int StatusOf(ReaderWindow w, string url, string method) =>
        w.Requests.LastOrDefault(request => request.Method == method && Same(request.Uri, url))?.Status ?? -1;

    /// <summary>瀏覽器回報的網址是正規化過的（例如 <c>%2e%2e</c> 已經解析），以同樣的方式正規化後比較。</summary>
    private static bool Same(string reported, string requested) =>
        string.Equals(new Uri(reported).AbsoluteUri, new Uri(requested).AbsoluteUri, StringComparison.OrdinalIgnoreCase)
        || string.Equals(reported, requested, StringComparison.OrdinalIgnoreCase);
}
