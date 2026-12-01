using MailDesk.WebView.Tests.Harness;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 瀏覽器的生命週期。每個測試結束時 <see cref="RegionWindow.RunAsync"/> 都會關閉視窗，
/// 並確認這個視窗啟動的瀏覽器程序全部結束、使用者資料資料夾可以刪除；這裡再驗證卸載與共用環境。
/// </summary>
public sealed class WebRegionLifetimeTests
{
    private const string Evidence = "web-region-lifetime.jsonl";

    [Fact]
    public Task Unloading_closes_the_browser_and_loading_again_restores_the_last_content() => RegionWindow.RunAsync(async (_, w) =>
    {
        int initialized = 0;
        w.Region.CoreWebView2Initialized += (_, _) => initialized++;
        await w.ShowAsync();
        await w.LoadAsync(RegionWindow.Page("<p id=\"content\">first</p>"));
        await w.EvaluateAsync("window.state = 'kept in memory'");

        // WPF 在移出視覺樹之後才以非同步方式引發 Unloaded
        w.Layout.Children.Remove(w.Region);
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(w.Region.CoreWebView2 is null), "the region is unloaded");
        bool exited = await w.BrowsersExitedAsync(TimeSpan.FromSeconds(30));

        w.Layout.Children.Add(w.Region);
        await w.WaitForReadyAsync();
        string content = await w.TextAsync("document.getElementById('content').textContent");
        string state = await w.EvaluateAsync("window.state ?? null");

        EvidenceFile.Append(Evidence, new { check = "unload and load again", browserExitedAfterUnload = exited, initialized, content, state });
        Assert.True(exited, "The browser processes did not end after the region was unloaded.");
        Assert.Equal(2, initialized);
        Assert.Equal("first", content);
        Assert.Equal("null", state);
    });

    [Fact]
    public Task Regions_with_equal_options_share_one_browser() => RegionWindow.RunAsync(async (_, w) =>
    {
        WebRegionControl second = w.CreateRegion();
        w.Side.Child = second;
        second.NavigateToString(RegionWindow.Page("second"));
        await w.ShowAsync();
        await w.LoadAsync(RegionWindow.Page("first"));
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(second.CoreWebView2 is not null), "the second browser is created");

        Assert.NotSame(w.Region.EnvironmentOptions, second.EnvironmentOptions);
        Assert.Equal(w.Region.CoreWebView2!.BrowserProcessId, second.CoreWebView2!.BrowserProcessId);
        EvidenceFile.Append(Evidence, new { check = "shared environment", browserProcess = second.CoreWebView2.BrowserProcessId });
    });
}
