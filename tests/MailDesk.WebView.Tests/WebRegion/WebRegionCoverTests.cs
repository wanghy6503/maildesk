using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Overlays;
using MailDesk.DesignSystem.Theming;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 以快照取代：強制回應的介面經由覆蓋層協調者蓋住網頁區，網頁區換成當下畫面的靜態快照，
/// 同一視窗的遮罩因此蓋得住它；釋放後換回即時內容。所有證據都是測試視窗自己的畫面像素。
/// </summary>
public sealed class WebRegionCoverTests
{
    private const string Evidence = "web-region-cover.jsonl";

    private static readonly string Pattern = RegionWindow.Page(
        "<div id=\"accent\" style=\"position:absolute;left:0;top:0;width:50%;height:100%;background:var(--md-accent-fill)\"></div>"
        + "<div style=\"position:absolute;left:62%;top:20%;width:24%;height:30%;background:var(--md-text-primary)\"></div>"
        + "<p style=\"position:absolute;left:55%;top:60%;margin:0;font:var(--md-font-body-size)/1.4 sans-serif;color:var(--md-text-primary)\">MailDesk 快照 Snapshot</p>",
        "body{background:var(--md-surface-content)}");

    [Fact]
    public Task Covering_before_there_is_any_content_shows_the_page_surface_not_white() => RegionWindow.RunAsync(async (theme, w) =>
    {
        // 深色主題的頁面底色不是白色，才分得出「底色」與「空白的白色」
        theme.Apply(theme.Settings with { Theme = ThemePreference.Dark });
        w.Region.Theme = theme;
        Color surface = RegionWindow.Token("Surface.Content");

        // 視窗出現之前就已經被蓋住：網頁區在載入時登記並立即被蓋住，這時瀏覽器還沒有建立
        IDisposable early = await OverlayCoordinator.For(w.Window).CoverAsync();
        await w.ShowAsync();
        WindowPixels beforeBrowser = await w.CaptureAsync();
        early.Dispose();

        // 瀏覽器已經建立但還沒有載入任何內容
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(w.Region.CoreWebView2 is not null), "the browser is created");
        WindowPixels beforeContent;
        using (await OverlayCoordinator.For(w.Window).CoverAsync())
        {
            beforeContent = await w.CaptureAsync();
        }

        AssertFilled(beforeBrowser, w, surface, "covered before the browser existed");
        AssertFilled(beforeContent, w, surface, "covered before any content was loaded");
        EvidenceFile.Append(Evidence, new { check = "cover before content", surface = RegionWindow.Hex(surface), beforeBrowser = RegionWindow.Hex(beforeBrowser.At(w.Region, 200, 200)), beforeContent = RegionWindow.Hex(beforeContent.At(w.Region, 200, 200)) });
    });

    [Fact]
    public Task A_region_that_is_collapsed_does_not_hold_up_covering() => RegionWindow.RunAsync(async (theme, w) =>
    {
        // 被收起的瀏覽器不繪製，擷取畫面不會完成；遮罩的對話框不能因此等不到顯示的時機。
        // 等待的時間短於擷取的時間上限，所以通過代表沒有去擷取，而不是等到逾時
        w.Region.Theme = theme;
        await w.ShowAsync();
        await w.LoadAsync(Pattern);
        w.Region.Visibility = Visibility.Collapsed;

        IDisposable hold = await OverlayCoordinator.For(w.Window).CoverAsync().WaitAsync(TimeSpan.FromSeconds(1));
        hold.Dispose();
        w.Region.Visibility = Visibility.Visible;
    });

    [Fact]
    public Task The_scrim_darkens_a_snapshot_that_is_identical_to_the_live_content() => RegionWindow.RunAsync(async (theme, w) =>
    {
        w.Region.Theme = theme;
        await w.ShowAsync();
        await w.LoadAsync(Pattern);
        Point[] samples = [new(150, 200), new(450, 150), new(450, 60)];
        Color accent = RegionWindow.Token("Accent.Fill");
        (WindowPixels live, _) = await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 150, 200), accent), "the page is drawn with the design tokens");

        WindowPixels covered;
        WindowPixels afterChange;
        using (await w.OpenScrimAsync())
        {
            Assert.True(w.Region.IsCovered);
            covered = await w.CaptureAsync();

            // 蓋住期間頁面的變化不會出現在畫面上：顯示的是靜態快照
            await w.EvaluateAsync("document.getElementById('accent').style.background = '#00c000'");
            afterChange = await w.CaptureAsync();
        }

        Color scrim = RegionWindow.Token("Surface.Scrim");
        foreach (Point sample in samples)
        {
            Color before = live.At(w.Region, sample.X, sample.Y);
            Color expected = Composite(before, scrim);
            Color after = covered.At(w.Region, sample.X, sample.Y);
            Assert.True(RegionWindow.Same(after, expected, tolerance: 2), $"At {sample} the live pixel {before} under the scrim should be {expected}, but the capture shows {after}.");
            Assert.True(Luminance(after) < Luminance(before) || Luminance(before) < 1, $"At {sample} the scrim did not darken {before} (got {after}).");
            Assert.Equal(after, afterChange.At(w.Region, sample.X, sample.Y));
        }

        // 遮罩下的畫面仍然分得出強調色區塊與底色：仍可辨識為原本的內容
        Assert.NotEqual(covered.At(w.Region, samples[0].X, samples[0].Y), covered.At(w.Region, samples[2].X, samples[2].Y));
        string directory = EvidenceDirectory();
        live.Save(Path.Combine(directory, "scrim-before.png"));
        covered.Save(Path.Combine(directory, "scrim-open.png"));
        EvidenceFile.Append(Evidence, new
        {
            check = "scrim over snapshot",
            samples = samples.Select(sample => new { at = $"{sample.X},{sample.Y}", live = RegionWindow.Hex(live.At(w.Region, sample.X, sample.Y)), covered = RegionWindow.Hex(covered.At(w.Region, sample.X, sample.Y)) }),
        });
    });

    [Fact]
    public Task The_snapshot_is_drawn_pixel_for_pixel_at_the_display_scale() => RegionWindow.RunAsync(async (theme, w) =>
    {
        w.Region.Theme = theme;
        await w.ShowAsync();
        // 一個實體像素寬的黑白條紋與文字：快照只要被重新取樣，兩者都會變模糊
        await w.LoadAsync(RegionWindow.Page(
            "<canvas id=\"stripes\" style=\"display:block\"></canvas><p style=\"margin:8px;font:14px/1.4 sans-serif\">The quick brown fox 敏捷的棕色狐狸</p>"
            + "<script>const c = document.getElementById('stripes'); const w = Math.round(240 * devicePixelRatio), h = Math.round(24 * devicePixelRatio);"
            + "c.width = w; c.height = h; c.style.width = (w / devicePixelRatio) + 'px'; c.style.height = (h / devicePixelRatio) + 'px';"
            + "const g = c.getContext('2d'); g.fillStyle = '#fff'; g.fillRect(0, 0, w, h); g.fillStyle = '#000'; for (let x = 0; x < w; x += 2) g.fillRect(x, 0, 1, h);</script>",
            "body{background:#fff}"));
        string ratio = await w.EvaluateAsync("window.devicePixelRatio");
        WindowPixels live = (await w.CaptureUntilAsync(pixels => Luminance(pixels.At(w.Region, 100, 12)) is < 1 or > 254, "the stripes are drawn")).Pixels;

        WindowPixels covered;
        using (await OverlayCoordinator.For(w.Window).CoverAsync())
        {
            covered = await w.CaptureAsync();
        }

        Int32Rect bounds = live.Bounds(w.Region);
        int different = 0;
        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
        {
            for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
            {
                different += live.AtPixel(x, y) == covered.AtPixel(x, y) ? 0 : 1;
            }
        }

        string directory = EvidenceDirectory();
        live.Save(Path.Combine(directory, "pixel-live.png"));
        covered.Save(Path.Combine(directory, "pixel-snapshot.png"));
        EvidenceFile.Append(Evidence, new { check = "snapshot pixel for pixel", devicePixelRatio = ratio, area = $"{bounds.Width}x{bounds.Height}", differentPixels = different });
        Assert.Equal("1.75", ratio);
        Assert.Equal(0, different);
    });

    [Fact]
    public Task Covering_a_page_that_is_shown_but_still_loading_shows_its_snapshot() => RegionWindow.RunAsync(async (theme, w) =>
    {
        w.Region.Theme = theme;
        await w.ShowAsync();
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(w.Region.CoreWebView2 is not null), "the browser is created");

        // 頁面中的圖片一直沒有回應：文件已經畫在畫面上，但整個載入要等圖片結束才算完成
        CoreWebView2 core = w.Region.CoreWebView2!;
        CoreWebView2Deferral? held = null;
        bool completed = false;
        core.AddWebResourceRequestedFilter("https://held.test/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, args) => held ??= args.GetDeferral();
        core.NavigationCompleted += (_, _) => completed = true;
        try
        {
            await w.LoadAsync(RegionWindow.Page("<img src=\"https://held.test/image.png\" width=\"1\" height=\"1\">", "body{background:var(--md-accent-fill)}"));
            Color accent = RegionWindow.Token("Accent.Fill");
            await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), accent), "the page is drawn");

            // 請求事件與畫面更新各自排在介面執行緒上，畫面先出現時事件可能還沒送達
            await RegionWindow.WaitUntilAsync(() => Task.FromResult(held is not null), "the image request is held back");
            Assert.False(completed, "The page finished loading although its image was held back.");

            WindowPixels covered;
            using (await OverlayCoordinator.For(w.Window).CoverAsync())
            {
                covered = await w.CaptureAsync();
            }

            // 使用者看得到的內容就要出現在快照中，而不是一塊底色
            Assert.Equal(accent, covered.At(w.Region, 300, 200));
            EvidenceFile.Append(Evidence, new { check = "cover while loading", accent = RegionWindow.Hex(accent), covered = RegionWindow.Hex(covered.At(w.Region, 300, 200)), loadCompleted = completed });
        }
        finally
        {
            held?.Complete();
        }
    });

    [Fact]
    public Task Ten_rounds_of_cover_release_and_change_always_show_the_live_content() => RegionWindow.RunAsync(async (theme, w) =>
    {
        w.Region.Theme = theme;
        await w.ShowAsync();
        // 第一頁以 tokens 著色：tokens 在網頁區處理完文件解析後才套用，畫面出現這個顏色時，第一次蓋住一定擷取得到快照
        await w.LoadAsync(RegionWindow.Page(string.Empty, "body{background:var(--md-accent-fill)}"));
        Color scrim = RegionWindow.Token("Surface.Scrim");
        Color current = RegionWindow.Token("Accent.Fill");
        await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), current), "the first page is drawn");

        List<object> rounds = [];
        for (int round = 1; round <= 10; round++)
        {
            Color next = Color.FromRgb((byte)(round * 23), (byte)(250 - (round * 19)), (byte)(60 + (round * 17)));
            Color underScrim;
            using (await w.OpenScrimAsync())
            {
                underScrim = (await w.CaptureAsync()).At(w.Region, 300, 200);
            }

            // 釋放之後由主機改變頁面，畫面必須反映新內容，而不是殘留的快照
            await w.EvaluateAsync($"document.body.style.background = 'rgb({next.R}, {next.G}, {next.B})'");
            (WindowPixels pixels, long elapsed) = await w.CaptureUntilAsync(
                pixels => RegionWindow.Same(pixels.At(w.Region, 300, 200), next), $"round {round} shows the new content", 3000);

            Assert.True(RegionWindow.Same(underScrim, Composite(current, scrim), tolerance: 2), $"Round {round}: the covered region showed {underScrim} instead of the previous content under the scrim.");
            rounds.Add(new { round, coveredPixel = RegionWindow.Hex(underScrim), newContent = RegionWindow.Hex(next), shownAfterMilliseconds = elapsed });
            if (round == 10)
            {
                pixels.Save(Path.Combine(EvidenceDirectory(), "round-10-live.png"));
            }

            current = next;
        }

        EvidenceFile.Append(Evidence, new { check = "ten rounds", rounds });
    });

    [Fact]
    public Task Resizing_while_covered_keeps_the_snapshot_at_the_top_left_and_the_live_content_follows_after_release() => RegionWindow.RunAsync(async (theme, w) =>
    {
        theme.Apply(theme.Settings with { Theme = ThemePreference.Dark });
        w.Region.Theme = theme;
        await w.ShowAsync();
        await w.LoadAsync(RegionWindow.Page(string.Empty, "body{background:var(--md-accent-fill)}"));
        Color accent = RegionWindow.Token("Accent.Fill");
        Color surface = RegionWindow.Token("Surface.Content");
        await w.CaptureUntilAsync(pixels => RegionWindow.Same(pixels.At(w.Region, 100, 100), accent), "the page is drawn");
        double oldWidth = w.Region.ActualWidth;
        double oldHeight = w.Region.ActualHeight;

        WindowPixels resized;
        using (await OverlayCoordinator.For(w.Window).CoverAsync())
        {
            w.Window.Width += 200;
            w.Window.Height += 100;
            resized = await w.CaptureAsync();
        }

        resized.Save(Path.Combine(EvidenceDirectory(), "resized-while-covered.png"));

        // 快照維持原本的像素大小放在左上，新增的範圍以頁面底色補滿，不被拉伸
        Assert.Equal(accent, resized.At(w.Region, oldWidth - 10, oldHeight - 10));
        Assert.Equal(surface, resized.At(w.Region, oldWidth + 100, 50));
        Assert.Equal(surface, resized.At(w.Region, 50, oldHeight + 50));

        // 釋放之後即時內容是新的尺寸
        await w.CaptureUntilAsync(
            pixels => RegionWindow.Same(pixels.At(w.Region, w.Region.ActualWidth - 10, w.Region.ActualHeight - 10), accent),
            "the live content fills the resized region");
        double innerWidth = double.Parse(await w.EvaluateAsync("window.innerWidth"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(innerWidth, w.Region.ActualWidth - 1, w.Region.ActualWidth + 1);
        EvidenceFile.Append(Evidence, new { check = "resize while covered", oldWidth, newWidth = w.Region.ActualWidth, innerWidth });
    });

    internal static Color Composite(Color under, Color over)
    {
        double alpha = over.A / 255.0;
        return Color.FromRgb(Blend(under.R, over.R), Blend(under.G, over.G), Blend(under.B, over.B));

        byte Blend(byte below, byte above) => (byte)Math.Round((below * (1 - alpha)) + (above * alpha));
    }

    internal static double Luminance(Color color) => (0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B);

    internal static string EvidenceDirectory()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "evidence", "web-region");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void AssertFilled(WindowPixels pixels, RegionWindow w, Color surface, string situation)
    {
        for (double y = 10; y < w.Region.ActualHeight; y += 60)
        {
            for (double x = 10; x < w.Region.ActualWidth; x += 80)
            {
                Color actual = pixels.At(w.Region, x, y);
                Assert.True(actual == surface, $"When {situation}, the region at ({x}, {y}) showed {actual} instead of the page surface {surface}.");
            }
        }
    }
}
