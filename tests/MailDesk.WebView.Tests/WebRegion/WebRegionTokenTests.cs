using System.Text.Json;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 把 tokens 傳給頁面：頁面不需要任何配合的指令碼，主機在每份文件載入時與主題改變時，
/// 把目前所有 CSS 變數設在根元素上並標示主題。頁面自己的預設值故意設成洋紅色，畫面出現洋紅色就表示沒有被覆寫。
/// </summary>
public sealed class WebRegionTokenTests
{
    private const string Evidence = "web-region-tokens.jsonl";

    private static readonly string Page = RegionWindow.Page(string.Empty, ":root{--md-surface-content:#ff00ff}body{background:var(--md-surface-content)}");

    [Fact]
    public Task Every_variable_and_the_theme_name_reach_the_page_and_follow_theme_changes() => RegionWindow.RunAsync(async (theme, w) =>
    {
        w.Region.Theme = theme;
        w.Side.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Md.Brush.Surface.Content");
        await w.ShowAsync();
        await w.LoadAsync(Page);

        List<object> captures = [];
        foreach ((ThemePreference preference, string name) in new[] { (ThemePreference.Light, "light"), (ThemePreference.Dark, "dark"), (ThemePreference.HighContrast, "high-contrast") })
        {
            theme.Apply(theme.Settings with { Theme = preference });
            Color surface = theme.Colors["Surface.Content"];
            (_, long elapsed) = await w.CaptureUntilAsync(
                pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), surface), $"the page shows the {name} surface");

            // WPF 自己的畫面也要畫完新主題，才比較接縫兩邊
            WindowPixels pixels = (await w.CaptureUntilAsync(
                pixels => RegionWindow.Same(pixels.At(w.Side, 80, 200), surface), $"the WPF panel shows the {name} surface")).Pixels;

            Assert.Equal(name, await w.TextAsync("document.documentElement.dataset.theme"));
            Dictionary<string, string> applied = JsonSerializer.Deserialize<Dictionary<string, string>>(await w.EvaluateAsync(
                $"Object.fromEntries({JsonSerializer.Serialize(theme.CssVariables.Keys)}.map(n => [n, document.documentElement.style.getPropertyValue(n)]))"))!;
            Assert.Equal(theme.CssVariables.OrderBy(pair => pair.Key), applied.OrderBy(pair => pair.Key));

            // 網頁區的表面與相鄰的 WPF 表面是同一個像素值
            Assert.Equal(pixels.At(w.Side, 80, 200), pixels.At(w.Region, 5, 200));
            pixels.Save(Path.Combine(WebRegionCoverTests.EvidenceDirectory(), $"tokens-{name}.png"));
            captures.Add(new { theme = name, token = RegionWindow.Hex(surface), wpfPixel = RegionWindow.Hex(pixels.At(w.Side, 80, 200)), webPixel = RegionWindow.Hex(pixels.At(w.Region, 300, 200)), shownAfterMilliseconds = elapsed, variables = applied.Count });
        }

        EvidenceFile.Append(Evidence, new { check = "theme changes", captures });
    });

    [Fact]
    public Task A_new_document_gets_the_current_tokens_without_a_theme_change() => RegionWindow.RunAsync(async (theme, w) =>
    {
        theme.Apply(theme.Settings with { Theme = ThemePreference.Dark });
        w.Region.Theme = theme;
        await w.ShowAsync();
        await w.LoadAsync(Page);
        Color surface = theme.Colors["Surface.Content"];
        await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), surface), "the first document shows the dark surface");

        w.Region.NavigateToString(Page.Replace("window.ready = true", "window.ready = true; window.second = true", StringComparison.Ordinal));
        await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("window.second === true") == "true", "the second document is loaded");
        await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), surface), "the second document shows the dark surface");
        Assert.Equal("dark", await w.TextAsync("document.documentElement.dataset.theme"));
    });

    [Fact]
    public Task Without_a_theme_the_page_keeps_its_own_values() => RegionWindow.RunAsync(async (theme, w) =>
    {
        await w.ShowAsync();
        await w.LoadAsync(Page);
        theme.Apply(theme.Settings with { Theme = ThemePreference.Dark });

        await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), Color.FromRgb(0xFF, 0x00, 0xFF)), "the page shows its own magenta default");
        Assert.Equal("null", await w.EvaluateAsync("document.documentElement.getAttribute('data-theme')"));
        Assert.Equal("\"\"", await w.EvaluateAsync("document.documentElement.getAttribute('style') ?? ''"));
    });
}
