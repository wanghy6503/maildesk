using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.DesignSystem.Overlays;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 網頁內容與 WPF 內容的實際像素。左邊是 WPF 色塊、右邊是網頁色塊，同一列使用同一個 token 或同一個色碼，
/// 在瀏覽器預設的色彩處理與網頁區的預設參數下分別量測，量測值寫進證據檔。
/// 只斷言與顯示器無關的事：擷取忠實、網頁區預設參數下兩邊相同；預設色彩處理的差異只記錄，因為它取決於顯示器的色彩描述檔。
/// </summary>
public sealed class ColorManagementTests
{
    private const string Evidence = "web-region-colors.jsonl";
    private const double Row = 40;

    private static readonly string[] Tokens = ["Surface.Content", "Surface.Window", "Surface.Selected", "Accent.Fill", "Text.Primary"];
    private static readonly Color Green = Color.FromRgb(0x00, 0xC0, 0x00);

    public static TheoryData<string, ThemePreference> Modes => new()
    {
        { string.Empty, ThemePreference.Light },
        { string.Empty, ThemePreference.Dark },
        { WebRegionEnvironmentOptions.DefaultBrowserArguments, ThemePreference.Light },
        { WebRegionEnvironmentOptions.DefaultBrowserArguments, ThemePreference.Dark },
    };

    [Theory]
    [MemberData(nameof(Modes))]
    public Task Web_and_WPF_swatches_of_the_same_color(string colorArguments, ThemePreference preference) => RegionWindow.RunAsync(
        async (theme, w) =>
        {
            theme.Apply(theme.Settings with { Theme = preference });
            w.Region.Theme = theme;
            byte[] png = SolidPng(Green);

            var side = new StackPanel();
            foreach (string token in Tokens)
            {
                var swatch = new Border { Height = Row };
                swatch.SetResourceReference(Border.BackgroundProperty, "Md.Brush." + token);
                side.Children.Add(swatch);
            }

            side.Children.Add(new Border { Height = Row, Background = new SolidColorBrush(Green) });
            side.Children.Add(new Image { Height = Row, Stretch = Stretch.Fill, Source = BitmapFrame.Create(new MemoryStream(png)) });
            w.Side.Child = side;

            string rows = string.Concat(Tokens.Select(token => $"<div style=\"height:{Row}px;background:var({CssVariables.Name(token)})\"></div>"))
                + $"<div style=\"height:{Row}px;background:#00c000\"></div>"
                + $"<img style=\"display:block;width:100%;height:{Row}px\" src=\"data:image/png;base64,{Convert.ToBase64String(png)}\">"
                // 標記為 Display P3 色域的圖片：由瀏覽器自己編碼，PNG 內嵌 Display P3 的色彩描述檔
                + $"<img id=\"p3\" style=\"display:block;width:100%;height:{Row}px\">"
                + "<script>const c = document.createElement('canvas'); c.width = c.height = 4; const g = c.getContext('2d', { colorSpace: 'display-p3' });"
                + "g.fillStyle = 'color(display-p3 0 1 0)'; g.fillRect(0, 0, 4, 4); document.getElementById('p3').src = c.toDataURL('image/png');</script>";
            await w.ShowAsync();
            await w.LoadAsync(RegionWindow.Page(rows));
            Color expectedFirst = theme.Colors[Tokens[0]];
            await RegionWindow.WaitUntilAsync(async () => await w.TextAsync("document.documentElement.dataset.theme ?? ''") != string.Empty, "the tokens are applied");
            await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("document.getElementById('p3').complete") == "true", "the tagged image is decoded");
            WindowPixels pixels = await w.CaptureAsync();

            WindowPixels snapshot;
            using (await OverlayCoordinator.For(w.Window).CoverAsync())
            {
                snapshot = await w.CaptureAsync();
            }

            string mode = colorArguments.Length == 0 ? "browser default" : colorArguments;
            string[] names = [.. Tokens, "css #00C000", "untagged png #00C000", "display-p3 png (0, 1, 0)"];
            List<object> measured = [];
            for (int i = 0; i < names.Length; i++)
            {
                double y = (i * Row) + (Row / 2);
                Color? expected = i < Tokens.Length ? theme.Colors[Tokens[i]] : i < Tokens.Length + 2 ? Green : null;
                Color? wpf = i < Tokens.Length + 2 ? pixels.At(w.Side, RegionWindow.SideWidth / 2, y) : null;
                Color web = pixels.At(w.Region, 200, y);
                Color snap = snapshot.At(w.Region, 200, y);
                measured.Add(new
                {
                    name = names[i],
                    value = expected is { } value ? RegionWindow.Hex(value) : null,
                    wpf = wpf is { } wpfColor ? RegionWindow.Hex(wpfColor) : null,
                    web = RegionWindow.Hex(web),
                    snapshot = RegionWindow.Hex(snap),
                    webEqualsWpf = wpf == web,
                });

                if (expected is { } token)
                {
                    // 擷取方式本身是忠實的：WPF 色塊擷取到的就是 token 值
                    Assert.True(wpf == token, $"{names[i]}: the captured WPF swatch is {wpf} but the value is {token}; the capture itself changes colors.");
                    if (colorArguments == WebRegionEnvironmentOptions.DefaultBrowserArguments)
                    {
                        Assert.True(web == wpf, $"{names[i]}: the web swatch is {web} but the WPF swatch next to it is {wpf}.");
                        Assert.True(snap == wpf, $"{names[i]}: the snapshot is {snap} but the WPF swatch next to it is {wpf}.");
                    }
                }
            }

            pixels.Save(Path.Combine(WebRegionCoverTests.EvidenceDirectory(), $"colors-{(colorArguments.Length == 0 ? "browser-default" : "web-region-default")}-{preference}.png".ToLowerInvariant()));
            EvidenceFile.Append(Evidence, new
            {
                mode,
                theme = preference.ToString(),
                runtime = w.Region.CoreWebView2!.Environment.BrowserVersionString,
                devicePixelRatio = await w.EvaluateAsync("window.devicePixelRatio"),
                firstToken = RegionWindow.Hex(expectedFirst),
                measured,
            });
        },
        colorArguments);

    private static byte[] SolidPng(Color color)
    {
        byte[] pixels = [.. Enumerable.Repeat(new[] { color.B, color.G, color.R, (byte)255 }, 16).SelectMany(pixel => pixel)];
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 16)));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
