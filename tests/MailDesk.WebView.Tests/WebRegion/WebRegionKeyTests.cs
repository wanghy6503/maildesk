using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 瀏覽器回報的加速鍵。開發者工具協定送出的按鍵會進到頁面，但實測不會引發控制器的加速鍵事件，
/// 因此這裡把按鍵訊息直接投遞給測試視窗中瀏覽器自己的子視窗：不需要前景，也不可能送到其他程式。
/// </summary>
public sealed class WebRegionKeyTests
{
    private const string Evidence = "web-region-keys.jsonl";

    private const int F5 = 0x74;
    private const int F6 = 0x75;
    private const int Escape = 0x1B;
    private const int Control = 0x11;
    private const int Shift = 0x10;

    private static readonly string Page = RegionWindow.Page(
        "<input id=\"field\">",
        string.Empty).Replace("window.ready = true;", "window.keys = []; document.addEventListener('keydown', e => window.keys.push(e.key)); window.ready = true;", StringComparison.Ordinal);

    [Fact]
    public Task Accelerator_keys_reported_by_the_browser_raise_the_event_with_the_key_and_the_modifiers() => RegionWindow.RunAsync(async (_, w) =>
    {
        List<string> reported = [];
        List<string> windowPreview = [];
        w.Region.AcceleratorKeyPressed += (_, e) =>
        {
            reported.Add($"{e.Modifiers}+{e.Key}");
            e.Handled = true;
        };
        w.Window.PreviewKeyDown += (_, e) => windowPreview.Add(e.Key.ToString());
        await w.ShowAsync();
        await w.LoadAsync(Page);

        // 測試期間瀏覽器不執行任何加速鍵的預設行為（例如 Ctrl+Shift+P 會開啟系統的列印對話框）
        w.Region.CoreWebView2!.Settings.AreBrowserAcceleratorKeysEnabled = false;
        nint browser = BrowserWindowKeys.Find(w.Window, "Chrome_WidgetWin_1");
        Assert.NotEqual(0, browser);

        await PressAsync(browser, F6, reported, "None+F6");
        await PressAsync(browser, Escape, reported, "None+Escape");
        using (BrowserWindowKeys.HoldModifiers(Control, Shift))
        {
            await PressAsync(browser, 'P', reported, "Control, Shift+P");
        }

        // 不帶修飾鍵的一般字母不是加速鍵，瀏覽器不會回報
        BrowserWindowKeys.Press(browser, 'A');
        await Task.Delay(500);

        EvidenceFile.Append(Evidence, new { check = "accelerator keys without focus", reported, windowPreview, foreground = BrowserWindowKeys.IsForeground(w.Window) });
        Assert.Equal(["None+F6", "None+Escape", "Control, Shift+P"], reported);

        // 標準控制項把加速鍵當作自己的 PreviewKeyDown 引發，所以視窗層級的 PreviewKeyDown 也看得到
        Assert.Equal(["F6", "Escape", "P"], windowPreview);
        Assert.False(BrowserWindowKeys.IsForeground(w.Window));
    });

    /// <summary>
    /// 需要讓瀏覽器真的取得鍵盤焦點：這會啟用測試視窗，系統允許時還會讓它成為前景視窗，
    /// 所以只在沒有人使用的桌面上明確要求時執行（<c>--explicit only</c>）。
    /// </summary>
    [Fact(Explicit = true)]
    public Task With_focus_in_the_page_a_handled_key_never_reaches_it_and_an_unhandled_key_keeps_the_browser_behaviour() => RegionWindow.RunAsync(async (_, w) =>
    {
        bool handle = false;
        List<bool> focusChanges = [];
        w.Region.AcceleratorKeyPressed += (_, e) => e.Handled = handle;
        w.Region.ContentFocusChanged += (_, _) => focusChanges.Add(w.Region.IsKeyboardFocusInContent);
        var next = new Button { Content = "next" };
        w.Side.Child = next;
        await w.ShowAsync();
        await w.LoadAsync(Page);
        nint browser = BrowserWindowKeys.Find(w.Window, "Chrome_WidgetWin_1");

        Assert.True(w.Region.FocusContent());
        await RegionWindow.WaitUntilAsync(async () => w.Region.IsKeyboardFocusInContent && await w.EvaluateAsync("document.hasFocus()") == "true", "the page has keyboard focus");
        bool foreground = BrowserWindowKeys.IsForeground(w.Window);

        List<object> results = [];
        foreach (bool handled in new[] { true, false })
        {
            handle = handled;
            await w.EvaluateAsync("window.keys.length = 0");
            BrowserWindowKeys.Press(browser, F6);
            await Task.Delay(500);
            string keys = await w.EvaluateAsync("window.keys.join(',')");
            results.Add(new { key = "F6", handled, pageKeys = keys });
            Assert.Equal(handled ? "\"\"" : "\"F6\"", keys);

            // F5 的預設行為是重新載入頁面：已處理時頁面上的記號留著，沒有處理時頁面重新載入、記號消失
            await w.EvaluateAsync("window.marker = 42");
            BrowserWindowKeys.Press(browser, F5);
            await Task.Delay(1000);
            await w.WaitForReadyAsync();
            string marker = await w.EvaluateAsync("window.marker");
            results.Add(new { key = "F5", handled, marker });
            Assert.Equal(handled ? "42" : "null", marker);
            Assert.True(w.Region.FocusContent());
            await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("document.hasFocus()") == "true", "the page has keyboard focus again");
        }

        Assert.True(w.Region.MoveFocusOutOfContent(FocusNavigationDirection.Next));
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(!w.Region.IsKeyboardFocusInContent), "focus leaves the page");
        Assert.True(next.IsKeyboardFocused);
        Assert.True(focusChanges[0]);
        Assert.False(focusChanges[^1]);
        EvidenceFile.Append(Evidence, new { check = "accelerator keys with focus", foregroundWhileFocused = foreground, results, focusChanges });
    });

    private static async Task PressAsync(nint browser, int virtualKey, List<string> reported, string expected)
    {
        BrowserWindowKeys.Press(browser, virtualKey);
        await RegionWindow.WaitUntilAsync(() => Task.FromResult(reported.Contains(expected)), $"{expected} is reported", 3000);
    }
}
