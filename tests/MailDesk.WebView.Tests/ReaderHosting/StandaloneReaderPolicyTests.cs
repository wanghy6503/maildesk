using System.Globalization;
using System.Text.Json;
using System.Windows;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Reader;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 獨立閱讀視窗的配置下，閱讀區的瀏覽器政策與主閱讀區相同：主視窗的閱讀頁先以同一個 <see cref="ReaderHost"/> 接上，
/// 受測的頁面在另一個視窗、以自己的確認對話框接上（產品的獨立閱讀視窗就是這樣取得閱讀頁）。
/// 以主閱讀區同一組攻擊樣本與政策檢查：資產以外 403、框架零請求、新視窗與下載拒絕、點擊連結的導覽被取消並交給這個視窗的連結確認。
/// </summary>
public sealed class StandaloneReaderPolicyTests
{
    private const string Evidence = "reader-host-standalone.jsonl";

    [Fact]
    public Task The_standalone_page_shares_the_reading_zone_user_data_folder_and_is_served_with_the_same_headers() => ReaderWindow.RunAsync(
        async w =>
        {
            string main = w.MainRegion!.CoreWebView2!.Environment.UserDataFolder;
            string standalone = w.Core.Environment.UserDataFolder;
            ServedRequest page = w.Requests.Single(request => request.Uri.StartsWith($"{ReaderBrowser.Origin}/index.html?session=", StringComparison.Ordinal));

            EvidenceFile.Append(Evidence, new { check = "shared user data folder and headers", main, standalone, page });
            Assert.Equal(Path.Combine(w.Root, "profile", "webview", "reader"), standalone);
            Assert.Equal(main, standalone);
            Assert.NotEqual(w.MainPage!.Session, w.Page.Session);
            Assert.Equal(200, page.Status);
            Assert.Equal("nosniff", page.Headers["X-Content-Type-Options"]);
            Assert.Equal("no-store", page.Headers["Cache-Control"]);
            Assert.Equal("no-referrer", page.Headers["Referrer-Policy"]);
            Assert.Equal(ReaderBrowser.TrustedPageContentSecurityPolicy, page.Headers["Content-Security-Policy"]);
            await Task.CompletedTask;
        },
        standalone: true);

    [Fact]
    public Task Requests_other_than_the_page_assets_are_refused_with_403() => ReaderWindow.RunAsync(
        async w =>
        {
            (string Url, string Method, int Status)[] probes =
            [
                ($"{ReaderBrowser.Origin}/page.css", "GET", 200),
                ($"{ReaderBrowser.Origin}/page.css", "POST", 403),
                ($"{ReaderBrowser.Origin}/missing.js", "GET", 403),
                ($"{ReaderBrowser.Origin}/notes.txt", "GET", 403),
                ($"{ReaderBrowser.Origin}/..%5C{TestTrustedPage.OutsideFileName}", "GET", 403),
                ($"{ReaderBrowser.Origin}/%2e%2e/{TestTrustedPage.OutsideFileName}", "GET", 403),
                ($"https://other.maildesk.invalid/page.css", "GET", 403),
                ($"{w.Remote.RemoteOrigin}/pixel.gif", "GET", 403),
            ];

            string json = JsonSerializer.Serialize(probes.Select(probe => new { url = probe.Url, method = probe.Method }));
            await w.EvaluateAsync($"window.probeResults = null; const worker = new Worker('./probe-worker.js'); worker.onmessage = (e) => window.probeResults = e.data; worker.postMessage({json});");
            await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("window.probeResults !== null") == "true", "the probes finish");

            var observed = probes.Select(probe => (probe.Url, probe.Method, Observed: StatusOf(w, probe.Url, probe.Method), probe.Status)).ToList();
            EvidenceFile.Append(Evidence, new
            {
                check = "requests refused",
                observed = observed.Select(entry => new { entry.Url, entry.Method, entry.Observed, expected = entry.Status }),
                remoteRequests = w.Remote.Requests.Count,
                remoteConnections = w.Remote.Connections,
            });
            Assert.All(observed, entry => Assert.True(entry.Observed == entry.Status, $"{entry.Method} {entry.Url}: {entry.Observed}, expected {entry.Status}"));
            Assert.Empty(w.Remote.Requests);
            Assert.Equal(0, w.Remote.Connections);
        },
        standalone: true);

    [Fact]
    public Task Mail_frames_make_no_requests_and_no_connection_reaches_the_remote_server() => ReaderWindow.RunAsync(
        async w =>
        {
            string[] samples = [.. AttackCorpus.Names.Where(name => name != AttackCorpus.LargeDocument)];
            int before = w.Requests.Count;
            await w.ShowAsync([.. samples.Select((name, index) => ($"m{index}", AttackCorpus.Render(name, w.Remote), 120))]);

            // 預先連線這類行為發生在框架載入之後，再等一下讓它們都發生
            await Task.Delay(2000);
            ServedRequest[] afterShow = [.. w.Requests.Skip(before)];
            string title = await w.EvaluateAsync("document.title");

            EvidenceFile.Append(Evidence, new
            {
                check = "mail frames make no requests",
                samples = samples.Length,
                requestsAfterShow = afterShow.Select(request => new { request.Uri, request.Status }),
                remoteRequests = w.Remote.Requests.Count,
                remoteConnections = w.Remote.Connections,
                title,
            });
            Assert.Empty(afterShow);
            Assert.Empty(w.Remote.Requests);
            Assert.Equal(0, w.Remote.Connections);
            Assert.Equal("\"reader host test page\"", title);
            Assert.DoesNotContain(w.Decisions, decision => decision.Kind == "frame-navigation" && decision.Decision == "allowed" && !decision.Uri.StartsWith("about:", StringComparison.Ordinal));
        },
        standalone: true);

    [Fact]
    public Task New_windows_and_downloads_are_refused() => ReaderWindow.RunAsync(
        async w =>
        {
            await w.EvaluateAsync($$"""
                const popup = window.open('{{w.Remote.RemoteOrigin}}/popup');
                window.popupClosed = popup === null || popup.closed;
                const link = document.createElement('a');
                link.href = './page.css';
                link.download = 'page.css';
                document.body.append(link);
                link.click();
                """);
            await ReaderWindow.WaitUntilAsync(() => w.Decisions.Any(decision => decision.Kind == "download"), "the download is refused");
            string popupClosed = await w.EvaluateAsync("window.popupClosed");

            PolicyDecision window = w.Decisions.Single(decision => decision.Kind == "new-window");
            EvidenceFile.Append(Evidence, new
            {
                check = "new window and download",
                decisions = w.Decisions.Where(decision => decision.Kind is "new-window" or "download"),
                popupClosed,
            });
            Assert.Equal("refused", window.Decision);
            Assert.Equal("cancelled", w.Decisions.Single(decision => decision.Kind == "download").Decision);
            Assert.Equal("true", popupClosed);
            Assert.Empty(w.MainConfirmations.Shown);
            Assert.Empty(w.Remote.Requests);
            Assert.Equal(0, w.Remote.Connections);
        },
        standalone: true);

    [Fact]
    public Task A_users_click_on_a_link_is_cancelled_and_confirmed_in_the_standalone_window_not_the_main_window() => ReaderWindow.RunAsync(
        async w =>
        {
            string target = $"{w.Remote.RemoteOrigin}/landing?id=7";
            await w.ShowAsync(("m1", $"<a href=\"{target}\" style=\"display:block;width:300px;height:60px;background:#eef\">landing</a><p>keep me</p>", 200));
            Rect frame = await w.FrameRectAsync("m1");
            int loaded = w.MessagesOfType("frameLoaded").Count;

            int clicks = await ClickUntilAsync(w, new Point(frame.X + 20, frame.Y + 20), () => w.Confirmations.Shown.Count == 1);
            ConfirmationDialog dialog = w.Confirmations.Shown[0].Dialog;
            w.Confirmations.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
            await Task.Delay(1000);
            int frames = int.Parse(await w.EvaluateAsync("document.querySelectorAll('iframe').length"), CultureInfo.InvariantCulture);

            PolicyDecision[] navigations = [.. w.Decisions.Where(decision => decision.Kind == "frame-navigation" && decision.Uri == target)];
            EvidenceFile.Append(Evidence, new
            {
                check = "link click",
                clicks,
                navigations,
                dialog.Title,
                mainConfirmations = w.MainConfirmations.Shown.Count,
                frames,
                remoteRequests = w.Remote.Requests.Count,
            });
            Assert.NotEmpty(navigations);
            Assert.All(navigations, navigation => Assert.Equal(("cancelled", true), (navigation.Decision, navigation.UserInitiated)));
            Assert.Contains("remote.example.com", dialog.Title, StringComparison.Ordinal);
            Assert.Empty(w.MainConfirmations.Shown);
            Assert.Equal(1, frames);
            Assert.Equal(loaded, w.MessagesOfType("frameLoaded").Count);
            Assert.Empty(w.Opener.Opened);
            Assert.Empty(w.Remote.Requests);
            Assert.Equal(0, w.Remote.Connections);
        },
        standalone: true);

    private static int StatusOf(ReaderWindow w, string url, string method) =>
        w.Requests.LastOrDefault(request => request.Method == method && Same(request.Uri, url))?.Status ?? -1;

    /// <summary>瀏覽器回報的網址是正規化過的（例如 <c>%2e%2e</c> 已經解析），以同樣的方式正規化後比較。</summary>
    private static bool Same(string reported, string requested) =>
        string.Equals(new Uri(reported).AbsoluteUri, new Uri(requested).AbsoluteUri, StringComparison.OrdinalIgnoreCase)
        || string.Equals(reported, requested, StringComparison.OrdinalIgnoreCase);

    /// <summary>按一下直到預期的結果出現（最多三次）；合成的點擊偶爾沒有進入框架，重送即可。</summary>
    private static async Task<int> ClickUntilAsync(ReaderWindow w, Point point, Func<bool> done)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await w.ClickAsync(point);
            try
            {
                await ReaderWindow.WaitUntilAsync(done, "the click to take effect", 3000);
                return attempt;
            }
            catch (TimeoutException) when (attempt < 3)
            {
            }
        }

        return 3;
    }
}
