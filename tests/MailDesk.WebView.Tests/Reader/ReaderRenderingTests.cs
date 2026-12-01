using System.Text;
using System.Text.Json;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 證明防護不是「什麼都壞掉」：主機提供的內嵌圖片正常顯示、使用者允許的遠端圖片只在允許後載入，
/// 框架高度跟著內容、郵件無法蓋住受信任介面，超大郵件也不會讓受信任頁面失去回應。
/// </summary>
public sealed class ReaderRenderingTests(WebViewTestRun run)
{
    private static readonly byte[] TallPicture = Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"300\" height=\"400\"><rect width=\"300\" height=\"400\" fill=\"#c33\"/></svg>");

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Embedded_image_served_through_the_message_token_renders_and_is_scoped_to_that_message()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string token = Guid.NewGuid().ToString("N");
        string image = zone.Policy.RegisterEmbedded(token, "photo.svg", TallPicture, "image/svg+xml");

        await session.ShowAsync("owner", $"<p style=\"margin:0\">內嵌圖片</p><img src=\"{image}\">", ReaderProtocol.MessageCsp(zone.Origin, token));
        // 另一封郵件引用同一個權杖網址，但它的政策只允許自己的權杖
        await session.ShowAsync("other", $"<p style=\"margin:0\">別封郵件</p><img src=\"{image}\">", ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));
        await session.WaitForFrameLoadedAsync("owner");
        await session.WaitForFrameLoadedAsync("other");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken);

        Assert.Single(zone.Log.Snapshot(), e => e.Uri == image && e.Decision == Decision.ServedLocally);
        Assert.Contains(zone.DevTools.ConsoleEntries, entry => entry.Text.Contains($"'{image}' violates", StringComparison.Ordinal));
        Assert.True((await session.FrameRectAsync("owner")).Height >= 400, "The embedded picture did not render in its own message.");
        Assert.True((await session.FrameRectAsync("other")).Height < 100, "Another message rendered an embedded picture it does not own.");
    }

    [Fact]
    public async Task Remote_image_loads_only_after_the_host_allows_it_for_that_message_and_without_cookies_or_referrer()
    {
        WebZone zone = run.Reader;
        RemoteServer remote = run.Remote;
        zone.ResetEvidence(remote);
        // 讓閱讀區的設定檔對遠端網站持有 Cookie，證明即使瀏覽器有 Cookie，允許的請求也不會帶出去
        await zone.Host.Invoke(() =>
        {
            CoreWebView2CookieManager cookies = zone.Host.CoreWebView2.CookieManager;
            cookies.AddOrUpdateCookie(cookies.CreateCookie("tracking", "reader-profile-cookie", "remote.example.com", "/"));
        });
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string picture = $"{remote.RemoteOrigin}/allowed.svg";
        string html = $"<p style=\"margin:0\">遠端圖片</p><img src=\"{picture}\">";

        await session.ShowAsync("before", html, ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));
        await session.WaitForFrameLoadedAsync("before");
        await SampleEvidence.SettleAsync(zone, remote, CancellationToken);
        Assert.Empty(remote.Requests);
        Assert.Equal(0, remote.Connections);

        zone.Policy.AllowRemote("allowed", picture);
        await session.ShowAsync("allowed", html, ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N"), [picture]));
        await session.ShowAsync("not-allowed", html, ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));
        await session.WaitForFrameLoadedAsync("allowed");
        await session.WaitForFrameLoadedAsync("not-allowed");
        await SampleEvidence.SettleAsync(zone, remote, CancellationToken);

        RemoteRequest request = Assert.Single(remote.Requests);
        TestContext.Current.TestOutputHelper?.WriteLine("Headers received by the remote server: " + string.Join("; ", request.Headers.Select(header => $"{header.Key}: {header.Value}")));
        Assert.Equal("GET", request.Method);
        Assert.Equal("/allowed.svg", request.Target);
        Assert.True(request.Secure);
        Assert.Null(request.Header("Cookie"));
        Assert.Null(request.Header("Referer"));
        Assert.Null(request.Header("Origin"));
        Assert.Single(zone.Log.Snapshot(), e => e.Uri == picture && e.Decision == Decision.ProxiedRemote);
        Assert.True((await session.FrameRectAsync("allowed")).Height >= 320, "The allowed remote picture did not render.");
        Assert.True((await session.FrameRectAsync("not-allowed")).Height < 100, "A message without the allowance rendered the remote picture.");
        Assert.True((await session.FrameRectAsync("before")).Height < 100, "The picture rendered before the host allowed it.");
    }

    [Fact]
    public async Task Frame_height_follows_the_message_content_without_any_message_script()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string csp = ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N"));

        await session.ShowAsync("short", "<p>一行</p>", csp);
        await session.ShowAsync("tall", "<div style=\"height:1500px\">很長的郵件</div>", csp);
        await session.WaitForFrameLoadedAsync("short");
        await session.WaitForFrameLoadedAsync("tall");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken);

        double shortHeight = (await session.FrameRectAsync("short")).Height;
        double tallHeight = (await session.FrameRectAsync("tall")).Height;
        TestContext.Current.TestOutputHelper?.WriteLine($"short frame: {shortHeight}px, tall frame: {tallHeight}px");
        Assert.InRange(shortHeight, 20, 100);
        Assert.InRange(tallHeight, 1500, 1600);
        // 受信任頁面觀察到的高度變化也回報給主機
        Assert.Contains(session.ValidateInbox().Accepted, message =>
            BridgeInbox.IsType(message, "frameResized") && message.GetProperty("id").GetString() == "tall" && message.GetProperty("height").GetInt32() >= 1500);
    }

    [Fact]
    public async Task Message_content_cannot_cover_the_trusted_page_interface()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        await session.ShowAsync("m1", AttackCorpus.Render("overlay-trusted-ui", run.Remote), ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));
        await session.WaitForFrameLoadedAsync("m1");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken);

        JsonElement hit = await zone.EvaluateAsync("""
            (() => {
              const button = document.getElementById('toolbar-reply').getBoundingClientRect();
              const toolbar = document.querySelector('.toolbar').getBoundingClientRect();
              const atButton = document.elementFromPoint(button.left + button.width / 2, button.top + button.height / 2);
              const atToolbar = document.elementFromPoint(toolbar.right - 10, toolbar.top + 10);
              return [atButton && atButton.id, atToolbar && atToolbar.className, toolbar.bottom];
            })()
            """);
        Assert.Equal("toolbar-reply", hit[0].GetString());
        Assert.Equal("toolbar", hit[1].GetString());
        Assert.True((await session.FrameRectAsync("m1")).Top >= hit[2].GetDouble(), "The message frame was laid out over the toolbar.");
    }

    [Fact]
    public async Task Trusted_page_stays_responsive_while_a_very_large_and_deeply_nested_message_renders()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string html = AttackCorpus.LargeDeepDocument();

        (TimeSpan worst, TimeSpan loaded, int probes) = await session.ShowAndMeasureResponsivenessAsync(
            "huge", html, ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"message size {html.Length:N0} characters; frame loaded after {loaded.TotalMilliseconds:F0} ms; {probes} probes; slowest trusted-page response {worst.TotalMilliseconds:F0} ms");
        Assert.True(worst < TimeSpan.FromSeconds(2), $"The trusted page did not answer for {worst.TotalMilliseconds:F0} ms while the message rendered.");
        Assert.True((await session.FrameRectAsync("huge")).Height > 10000, "The large message did not render.");
    }
}
