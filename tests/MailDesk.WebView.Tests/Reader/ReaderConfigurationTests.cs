using System.Text;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>閱讀區設定本身的證據：程序配置對請求層政策的影響，以及兩個信任區彼此隔離。</summary>
public sealed class ReaderConfigurationTests(WebViewTestRun run)
{
    private static readonly byte[] Picture = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>");

    /// <summary>
    /// 記錄這個執行階段的行為：沙箱框架被放進獨立程序時，它們的請求完全不經過 WebResourceRequested，
    /// 主機既不能提供內嵌資源，也擋不住遠端請求（請求直接抵達遠端伺服器）。
    /// 閱讀區因此關閉這個程序配置；執行階段修正後這個測試會失敗，屆時應重新評估。
    /// </summary>
    [Fact]
    public async Task Requests_from_isolated_sandboxed_frames_bypass_the_host_request_policy()
    {
        RemoteServer remote = run.Remote;
        string remotePicture = $"{remote.RemoteOrigin}/bypass.gif";
        string Html(string image) => $"<img src=\"{image}\"><img src=\"{remotePicture}\">";
        string token = Guid.NewGuid().ToString("N");
        // 內容安全政策允許兩張圖片，但主機只登記了內嵌圖片、沒有允許遠端網址：遠端網址只該被請求層政策擋下
        string csp = ReaderProtocol.MessageCsp(WebViewTestRun.ReaderOrigin, token, [remotePicture]);

        WebZone isolated = await run.CreateReaderZoneAsync("reader-isolated", isolateSandboxedFrames: true);
        try
        {
            isolated.ResetEvidence(remote);
            // 這項比較記錄的是同一程序配置的請求層政策，受信任頁面使用那個配置允許遠端圖片的政策
            isolated.Policy.TransformDocument = html => ReaderProtocol.ReplaceTrustedPageCsp(html, ReaderProtocol.SameProcessTrustedPageCsp);
            string image = isolated.Policy.RegisterEmbedded(token, "a.svg", Picture, "image/svg+xml");
            ReaderSession session = await ReaderSession.OpenAsync(isolated);
            await session.ShowAsync("m1", Html(image), csp);
            await session.WaitForFrameLoadedAsync("m1");
            await SampleEvidence.SettleAsync(isolated, remote, TestContext.Current.CancellationToken);

            Assert.DoesNotContain(isolated.Log.Snapshot(), e => e.Uri == image || e.Uri == remotePicture);
            Assert.Contains(remote.Requests, request => request.Target == "/bypass.gif");
            Assert.Contains(isolated.DevTools.ConsoleEntries, entry => entry.Text.Contains("ERR_NAME_NOT_RESOLVED", StringComparison.Ordinal) && entry.Url == image);

            // 對照量測：框架在獨立程序時，超大郵件不佔用受信任頁面的主執行緒（只記錄，供取捨參考）
            (TimeSpan slowest, TimeSpan loaded, _) = await session.ShowAndMeasureResponsivenessAsync(
                "huge", AttackCorpus.LargeDeepDocument(), ReaderProtocol.MessageCsp(WebViewTestRun.ReaderOrigin, token));
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"isolated frames: large message loaded after {loaded.TotalMilliseconds:F0} ms; slowest trusted-page response {slowest.TotalMilliseconds:F0} ms");
        }
        finally
        {
            await isolated.DisposeAsync();
        }

        Assert.Empty(WebViewTestRun.CleanupProblems(isolated));

        // 同樣的郵件在閱讀區的設定下：兩個請求都經過主機，內嵌圖片由主機提供，遠端圖片被拒絕
        WebZone reader = run.Reader;
        reader.ResetEvidence(remote);
        reader.Policy.TransformDocument = html => ReaderProtocol.ReplaceTrustedPageCsp(html, ReaderProtocol.SameProcessTrustedPageCsp);
        string servedImage = reader.Policy.RegisterEmbedded(token, "a.svg", Picture, "image/svg+xml");
        ReaderSession readerSession = await ReaderSession.OpenAsync(reader);
        await readerSession.ShowAsync("m1", Html(servedImage), csp);
        await readerSession.WaitForFrameLoadedAsync("m1");
        await SampleEvidence.SettleAsync(reader, remote, TestContext.Current.CancellationToken);

        Assert.Contains(reader.Log.Snapshot(), e => e.Uri == servedImage && e.Decision == Decision.ServedLocally);
        Assert.Contains(reader.Log.Snapshot(), e => e.Uri == remotePicture && e.Decision == Decision.Denied);
        Assert.Empty(remote.Requests);
    }

    [Fact]
    public async Task Reader_and_editor_use_separate_profiles_that_share_no_cookies()
    {
        Assert.NotEqual(run.Reader.Host.UserDataFolder, run.Editor.Host.UserDataFolder);
        Assert.StartsWith(Path.GetTempPath(), run.Reader.Host.UserDataFolder, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetTempPath(), run.Editor.Host.UserDataFolder, StringComparison.OrdinalIgnoreCase);

        string marker = Guid.NewGuid().ToString("N");
        await run.Reader.Host.Invoke(() =>
        {
            CoreWebView2CookieManager cookies = run.Reader.Host.CoreWebView2.CookieManager;
            cookies.AddOrUpdateCookie(cookies.CreateCookie("zone", marker, "remote.example.com", "/"));
        });
        IReadOnlyList<string> readerCookies = await CookieValuesAsync(run.Reader);
        IReadOnlyList<string> editorCookies = await CookieValuesAsync(run.Editor);

        Assert.Contains(marker, readerCookies);
        Assert.DoesNotContain(marker, editorCookies);
    }

    // Cookie 物件只能在 WebView 的執行緒上讀取，因此在那裡取出值
    private static Task<IReadOnlyList<string>> CookieValuesAsync(WebZone zone) =>
        zone.Host.InvokeAsync(async () =>
        {
            List<CoreWebView2Cookie> cookies = await zone.Host.CoreWebView2.CookieManager.GetCookiesAsync("https://remote.example.com/");
            return (IReadOnlyList<string>)[.. cookies.Select(cookie => cookie.Value)];
        });
}
