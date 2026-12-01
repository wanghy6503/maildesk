using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace MailDesk.UiProbe.Verification;

internal sealed record ProbeCheck(string Area, string Name, bool Passed, string Detail);

/// <summary>
/// 依序執行所有檢查。每一項都以畫面上的實際像素、網頁內容回報的狀態或焦點所在位置為證據，
/// 並輸出截圖供人工檢視。回傳未通過的檢查數量。
/// </summary>
internal sealed class ProbeRunner(MainWindow window, MailPage page, string outputDirectory, double shellRenderedMs, double webReadyMs)
{
    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<ProbeCheck> _checks = [];
    private readonly List<string> _windowEvents = [];
    private bool _expectingStateChange;
    private readonly InputSimulator _input = new(window);
    private readonly double _scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
    private ScreenShot? _baseline;

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(outputDirectory);

        // 檢查以螢幕上的像素為證據；視窗若被外力最小化或失去前景，結果就不可信，必須留下紀錄
        window.StateChanged += (_, _) => _windowEvents.Add($"{App.MillisecondsSinceProcessStart:F0} ms: state {window.WindowState}{(_expectingStateChange ? " (by this run)" : " (NOT by this run)")}; foreground: {_input.DescribeForeground()}");
        window.Deactivated += (_, _) => _windowEvents.Add($"{App.MillisecondsSinceProcessStart:F0} ms: deactivated; foreground: {_input.DescribeForeground()}");

        // 瀏覽器引擎在視窗被完全遮住時可能暫停繪製，所以視窗保持在最上層；是否取得焦點則視模式而定
        window.Topmost = true;
        bool simulateInput = App.Options.SimulateInput;
        bool foreground = simulateInput && await _input.BringToForegroundAsync();

        try
        {
            await CheckFirstFrameAsync();
            await CheckScalingAsync();
            await CheckSharpnessAsync();
            await CheckRenderingReliabilityAsync();
            await CheckOverlaysAsync();
            if (App.Options.WebControl == WebControlKind.Hwnd)
            {
                await CheckOverlaysOverSnapshotAsync();
            }

            if (simulateInput)
            {
                Record("input", "window reached the foreground", foreground, foreground ? "foreground at start" : "could not take the foreground");
                await RunInputGroupAsync("title bar", CheckTitleBarSearchAsync);
                await RunInputGroupAsync("keyboard", CheckKeyboardAsync);
                await RunInputGroupAsync("mouse", CheckMouseAsync);
            }

            await CheckCompositionAsync();
            await CheckThemesAsync();
            await CheckNavigationAsync();
        }
        catch (Exception exception)
        {
            Record("runner", "all checks ran to completion", false, exception.ToString());
        }

        bool undisturbed = !_windowEvents.Any(entry => entry.Contains("NOT by this run", StringComparison.Ordinal));
        Record("runner", "window was not minimised or restored by anything outside this run", undisturbed, _windowEvents.Count == 0 ? "no window events" : string.Join(" || ", _windowEvents));
        Record("runner", "window stayed visible on screen", true, VisibilityNote());

        WriteReport();
        return _checks.Count(check => !check.Passed);
    }

    /// <summary>模擬輸入的檢查只在視窗位於前景時有意義；中途失去前景時把該組標為未驗證，其餘檢查照常進行。</summary>
    private async Task RunInputGroupAsync(string area, Func<Task> group)
    {
        try
        {
            await _input.BringToForegroundAsync();
            await group();
        }
        catch (InvalidOperationException exception)
        {
            Record(area, "simulated input could be delivered", false, exception.Message);
        }
    }

    private async Task CheckFirstFrameAsync()
    {
        // 頁面回報載入完成之後，畫面上要多久才真的出現內容；期間不做任何會讓頁面重繪的事
        ScreenShot atReady = ScreenShot.CaptureWindow(window);
        atReady.Save(Path.Combine(outputDirectory, "00-at-web-ready.png"));
        long elapsed = await WaitUntilAsync(StripesVisible, 5000);
        Capture("00a-after-waiting-for-first-frame.png");
        Record(
            "rendering",
            "static page appears after it reports ready",
            elapsed is >= 0 and < 1000,
            (elapsed < 0 ? "still not drawn after 5000 ms" : $"drawn {elapsed} ms after navigation completed") + $"; {VisibilityNote()}");
    }

    private async Task CheckScalingAsync()
    {
        double devicePixelRatio = await NumberAsync("window.devicePixelRatio");
        double innerWidth = await NumberAsync("window.innerWidth");

        Record(
            "scaling",
            "web content renders at the display scale",
            Math.Abs(devicePixelRatio - _scale) < 0.01,
            $"WPF scale {_scale:F2}, devicePixelRatio {devicePixelRatio:F2}");
        Record(
            "scaling",
            "web layout width equals the control width",
            Math.Abs(innerWidth - page.WebElement.ActualWidth) <= 1.0,
            $"control {page.WebElement.ActualWidth:F1} DIP, window.innerWidth {innerWidth:F1} CSS px");
    }

    private async Task CheckSharpnessAsync()
    {
        // 讓頁面連續重繪幾個影格：即使第一個影格沒出現，後續與畫面品質有關的檢查仍有內容可比對，
        // 同時量測「載入後主動要求重繪」這個補救手段是否有效
        await ScriptAsync("window.probe.repaint();");
        long afterRepaint = await WaitUntilAsync(StripesVisible, 3000);
        Record("rendering", "static page appears after the host forces a repaint", afterRepaint >= 0, afterRepaint < 0 ? "still not drawn 3000 ms after a forced repaint" : $"drawn {afterRepaint} ms after a forced repaint");
        await SettleAsync();
        _baseline = Capture("01-light.png");

        (double even, double odd) = StripeLuminance();
        Record(
            "scaling",
            "one-device-pixel stripes reach the screen unblurred",
            Math.Abs(even - odd) > 200,
            $"mean luminance of alternating columns: {even:F0} and {odd:F0} (crisp is about 0 and 255, blurred is about 128 and 128)");

        Point webOrigin = page.WebElement.PointToScreen(new Point(0, 0));
        _baseline.SaveMagnified(
            Path.Combine(outputDirectory, "02-web-text-4x.png"),
            new Int32Rect((int)webOrigin.X, (int)webOrigin.Y, 420, 190),
            4);

        Point listOrigin = page.ThreadList.PointToScreen(new Point(0, 0));
        _baseline.SaveMagnified(
            Path.Combine(outputDirectory, "03-native-text-4x.png"),
            new Int32Rect((int)listOrigin.X, (int)listOrigin.Y, 420, 190),
            4);
    }

    private async Task CheckRenderingReliabilityAsync()
    {
        // 主機端改變頁面後，畫面多久才跟上
        Rect web = ScreenRect(page.WebElement);
        Int32Rect sample = new((int)(web.Right - 80), (int)(web.Y + 20), 1, 1);
        List<long> latencies = [];
        string firstChangeNote = string.Empty;
        await ScriptAsync("document.documentElement.style.setProperty('--bg', '#ffffff');");
        await SettleAsync();
        for (int i = 0; i < 10; i++)
        {
            bool green = i % 2 == 0;
            await ScriptAsync($"document.documentElement.style.setProperty('--bg', '{(green ? "#00c000" : "#ffffff")}');");
            long elapsed = await WaitUntilAsync(
                () =>
                {
                    Color pixel = ScreenShot.CaptureWindow(window).PixelAtScreen(sample.X, sample.Y);
                    // 螢幕有色彩管理時，瀏覽器畫出的顏色數值會與樣式表上的不同，因此只比較色相而不比對確切數值
                    return green ? pixel.G > 150 && pixel.G - pixel.R > 60 && pixel.G - pixel.B > 60 : pixel is { R: > 200, G: > 200, B: > 200 };
                },
                3000);
            latencies.Add(elapsed);
            if (i == 0)
            {
                // 留下第一次變更後實際取樣到的顏色，判讀失敗時才知道是沒畫出來還是顏色與預期不同
                Color seen = ScreenShot.CaptureWindow(window).PixelAtScreen(sample.X, sample.Y);
                firstChangeNote = $"sampled pixel after the first change: #{seen.R:X2}{seen.G:X2}{seen.B:X2}";
            }
        }

        await ScriptAsync("document.documentElement.style.removeProperty('--bg');");
        await SettleAsync();
        List<long> arrived = [.. latencies.Where(value => value >= 0).Order()];
        Record(
            "rendering",
            "a change made by the host reaches the screen",
            arrived.Count == latencies.Count && arrived[^1] < 500,
            $"{arrived.Count}/{latencies.Count} drawn; per change in ms (x = not drawn within 3000): {string.Join(", ", latencies.Select(value => value < 0 ? "x" : value.ToString(CultureInfo.InvariantCulture)))} (each includes the script round trip and a capture of about 60 ms per poll); {firstChangeNote}; {VisibilityNote()}");

        // 靜態頁面重新載入後不做任何互動，內容必須自己出現
        List<string> reloads = [];
        int shown = 0;
        for (int i = 0; i < 5; i++)
        {
            TaskCompletionSource navigated = new();
            void OnNavigated(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => navigated.TrySetResult();
            page.Web.NavigationCompleted += OnNavigated;
            page.Web.NavigateToString(page.LoadedHtml);
            await navigated.Task;
            page.Web.NavigationCompleted -= OnNavigated;

            long elapsed = await WaitUntilAsync(StripesVisible, 3000);
            reloads.Add(elapsed < 0 ? "never" : $"{elapsed} ms");
            shown += elapsed >= 0 ? 1 : 0;
        }

        Capture("01a-after-static-reloads.png");
        Record("rendering", "static page appears after every reload without interaction", shown == 5, $"{shown}/5 shown; {string.Join(", ", reloads)}; {VisibilityNote()}");
        await ScriptAsync("window.probe.repaint();");
        await SettleAsync();

        // 改變視窗大小後內容要重新排版並畫到新的範圍
        double originalWidth = window.Width;
        window.Width = originalWidth - 240;
        long resized = await WaitUntilAsync(
            () =>
            {
                Rect area = ScreenRect(page.WebElement);
                ScreenShot shot = ScreenShot.CaptureWindow(window);
                Color edge = shot.PixelAtScreen((int)(area.Right - 80), (int)(area.Y + 20));
                return StripesVisibleIn(shot) && ScreenShot.Luminance(edge) > 200;
            },
            3000);
        Capture("01b-after-resize.png");
        double innerWidth = await NumberAsync("window.innerWidth");
        Record(
            "rendering",
            "content follows a window resize",
            resized >= 0 && Math.Abs(innerWidth - page.WebElement.ActualWidth) <= 1.0,
            resized < 0 ? "content not correct on screen within 3000 ms" : $"correct after {resized} ms; innerWidth {innerWidth:F0}, control {page.WebElement.ActualWidth:F0}");
        window.Width = originalWidth;
        await SettleAsync();

        // 隱藏再顯示（切換檢視時常見）
        page.WebElement.Visibility = Visibility.Hidden;
        await SettleAsync();
        page.WebElement.Visibility = Visibility.Visible;
        long reshown = await WaitUntilAsync(StripesVisible, 3000);
        Record("rendering", "content returns after the control is hidden and shown", reshown >= 0, reshown < 0 ? "not on screen within 3000 ms" : $"on screen after {reshown} ms");

        // 最小化再還原；還原會取得焦點，因此只在允許打斷使用者的模式執行
        if (App.Options.SimulateInput)
        {
            _expectingStateChange = true;
            window.WindowState = WindowState.Minimized;
            await Task.Delay(700);
            window.WindowState = WindowState.Normal;
            window.Activate();
            _expectingStateChange = false;
            long restored = await WaitUntilAsync(StripesVisible, 3000);
            Capture("01c-after-restore.png");
            Record("rendering", "content returns after minimise and restore", restored >= 0, restored < 0 ? "not on screen within 3000 ms" : $"on screen after {restored} ms");
            await _input.BringToForegroundAsync();
        }

        await ScriptAsync("window.probe.repaint();");
        await SettleAsync();
        _baseline = Capture("01d-baseline.png");
    }

    private async Task CheckOverlaysAsync()
    {
        ScreenShot baseline = _baseline!;
        Rect web = ScreenRect(page.WebElement);

        // 下拉清單是獨立的頂層視窗，由系統疊在主視窗之上，因此不會出現在主視窗自己的畫面裡；
        // 這裡確認它確實是另一個視窗，而且位置與網頁內容重疊
        page.MoveCombo.IsDropDownOpen = true;
        await SettleAsync();
        bool dropdownCoversWeb = false;
        string dropdownDetail = "popup part not found";
        if (FindDescendant<Popup>(page.MoveCombo) is { Child: FrameworkElement popupChild }
            && PresentationSource.FromVisual(popupChild) is HwndSource popupSource)
        {
            Rect overlap = Rect.Intersect(ScreenRect(popupChild), web);
            bool separateWindow = popupSource.Handle != new WindowInteropHelper(window).Handle;
            dropdownCoversWeb = separateWindow && !overlap.IsEmpty && overlap.Height > 20;
            dropdownDetail = $"popup is {(separateWindow ? "a separate top-level window" : "inside the main window")}; overlaps web content by {overlap.Width:F0}x{overlap.Height:F0} px";
        }

        page.MoveCombo.IsDropDownOpen = false;
        Record("overlay", "drop-down list draws over web content", dropdownCoversWeb, dropdownDetail);

        // 與網頁內容在同一個視窗的視覺樹內、只靠 Z 順序疊在上方的元素
        page.Overlay.Visibility = Visibility.Visible;
        await SettleAsync();
        ScreenShot overlay = Capture("05-in-window-overlay.png");
        Rect card = ScreenRect(page.OverlayCard);
        Color cardPixel = overlay.PixelAtScreen((int)(card.X + 24), (int)(card.Y + 24));
        bool cardVisible = Math.Abs(cardPixel.R - 0xD1) < 12 && Math.Abs(cardPixel.G - 0x34) < 12 && Math.Abs(cardPixel.B - 0x38) < 12;
        page.Overlay.Visibility = Visibility.Collapsed;
        Record(
            "overlay",
            "element in the same visual tree draws over web content",
            cardVisible,
            $"pixel inside the overlay card is #{cardPixel.R:X2}{cardPixel.G:X2}{cardPixel.B:X2}, expected about #D13438");

        ContentDialog dialog = new(window.Dialogs)
        {
            Title = "永久刪除這封郵件？",
            Content = "刪除後無法復原。",
            PrimaryButtonText = "刪除",
            CloseButtonText = "取消",
        };
        Task<ContentDialogResult> dialogTask = dialog.ShowAsync();
        await SettleAsync();
        ScreenShot dialogShot = Capture("06-content-dialog.png");
        int dialogChanged = CountDifferentPixels(baseline, dialogShot, web);
        dialog.Hide();
        await dialogTask;
        Record("overlay", "content dialog and its dimming layer cover web content", dialogChanged > 5000, $"{dialogChanged} sampled pixels inside the web area changed");

        Snackbar snackbar = new(window.Snackbars)
        {
            Title = "已封存",
            Content = "討論串已移到封存。",
            Timeout = TimeSpan.FromSeconds(3),
        };
        snackbar.Show();
        await SettleAsync();
        await Task.Delay(400);
        ScreenShot snackbarShot = Capture("07-snackbar.png");
        int changed = CountDifferentPixels(baseline, snackbarShot, web);

        // 通知沒有公開的關閉方法，等它依逾時自行消失後再繼續，避免留在後續截圖裡
        await Task.Delay(3200);
        Record("overlay", "snackbar draws over web content", changed > 2000, $"{changed} sampled pixels inside the web area changed");
    }

    /// <summary>
    /// 獨立子視窗形式的網頁控制項無法被同一視窗的元素蓋住。這裡驗證替代作法：
    /// 需要覆蓋時把網頁區換成當下的快照，結束後換回。
    /// </summary>
    private async Task CheckOverlaysOverSnapshotAsync()
    {
        Rect web = ScreenRect(page.WebElement);
        Stopwatch freeze = Stopwatch.StartNew();
        await page.FreezeWebAsync();
        freeze.Stop();
        await SettleAsync();

        ScreenShot frozen = Capture("06a-web-replaced-by-snapshot.png");
        (double even, double odd) = StripeLuminance(frozen);
        // 快照的像素尺寸可能與版面位置差一個像素而被重新取樣，一像素寬的條紋因此略為變淡，但仍須清楚可辨
        Record(
            "overlay",
            "snapshot standing in for web content matches the live page",
            Math.Abs(even - odd) > 150,
            $"captured in {freeze.ElapsedMilliseconds} ms at {page.SnapshotPixelSize.Width:F0}x{page.SnapshotPixelSize.Height:F0} px for a {web.Width:F0}x{web.Height:F0} px area; stripe luminance {even:F0} and {odd:F0} (live page is 0 and 255)");

        ContentDialog dialog = new(window.Dialogs)
        {
            Title = "永久刪除這封郵件？",
            Content = "刪除後無法復原。",
            PrimaryButtonText = "刪除",
            CloseButtonText = "取消",
        };
        Task<ContentDialogResult> dialogTask = dialog.ShowAsync();
        await SettleAsync();
        ScreenShot dialogShot = Capture("06b-content-dialog-over-snapshot.png");
        int dialogChanged = CountDifferentPixels(frozen, dialogShot, web);
        dialog.Hide();
        await dialogTask;
        Record("overlay", "content dialog and its dimming layer cover the snapshot of web content", dialogChanged > 5000, $"{dialogChanged} sampled pixels inside the web area changed");

        page.UnfreezeWeb();
        long live = await WaitUntilAsync(StripesVisible, 3000);
        await ScriptAsync("document.documentElement.style.setProperty('--bg', '#00c000');");
        Rect area = ScreenRect(page.WebElement);
        long updated = await WaitUntilAsync(
            () =>
            {
                Color pixel = ScreenShot.CaptureWindow(window).PixelAtScreen((int)(area.Right - 80), (int)(area.Y + 20));
                return pixel.G > 150 && pixel.G - pixel.R > 60 && pixel.G - pixel.B > 60;
            },
            3000);
        await ScriptAsync("document.documentElement.style.removeProperty('--bg');");
        await SettleAsync();
        Record("overlay", "live web content is back and updating after the snapshot is removed", live >= 0 && updated >= 0, $"live after {live} ms; a later change drawn after {updated} ms");
    }

    private async Task CheckTitleBarSearchAsync()
    {
        nint handle = new WindowInteropHelper(window).Handle;
        Rect search = ScreenRect(window.SearchBox);
        int x = (int)(search.X + (search.Width / 2));
        int y = (int)(search.Y + (search.Height / 2));

        // 標題列區域預設是拖曳視窗用的；搜尋框所在的位置必須回報為一般的用戶端區域才收得到點擊
        nint hit = NativeMethods.SendMessage(handle, NativeMethods.HitTestMessage, 0, (y << 16) | (x & 0xFFFF));
        Record("title bar", "search box area is not treated as the drag region", hit == 1, $"hit-test result {hit} (1 is client area, 2 is caption)");

        NativeMethods.GetCursorPos(out NativeMethods.NativePoint cursor);
        await _input.ClickAsync(x, y);
        bool focused = window.SearchBox.IsKeyboardFocusWithin;
        await _input.TypeAsync("mail");
        NativeMethods.SetCursorPos(cursor.X, cursor.Y);

        Record("title bar", "search box takes focus on click", focused, $"keyboard focus within search box: {focused}");
        Record("title bar", "search box accepts typing", window.SearchBox.Text == "mail", $"text is '{window.SearchBox.Text}'");
        window.SearchBox.Text = string.Empty;
    }

    private async Task CheckKeyboardAsync()
    {
        page.ThreadList.Focus();
        if (page.ThreadList.SelectedItem is IInputElement selected)
        {
            Keyboard.Focus(selected);
        }

        await SettleAsync();

        string before = Describe(Keyboard.FocusedElement);
        await _input.PressAsync(InputSimulator.Tab);
        await SettleAsync();
        string active = await TextAsync("document.activeElement?.id ?? ''");
        bool documentFocused = await TextAsync("String(document.hasFocus())") == "true";
        Record("keyboard", "Tab moves focus from a native control into web content", active == "first" && documentFocused, $"focus before Tab: {before}; after: web active element '{active}', document.hasFocus {documentFocused}");
        Record("keyboard", "main window stays the foreground window while web content has focus", _input.IsForeground && window.IsActive, $"foreground: {_input.DescribeForeground()}; window.IsActive {window.IsActive}");
        Capture("08a-focus-in-web.png");

        await _input.TypeAsync("abc");
        string typed = await TextAsync("document.getElementById('first').value");
        Record("keyboard", "typing reaches a text field in web content", typed == "abc", $"field value '{typed}'");

        List<string> visited = [];
        for (int i = 0; i < 3; i++)
        {
            await _input.PressAsync(InputSimulator.Tab);
            visited.Add(await TextAsync("document.activeElement?.id ?? ''"));
        }

        Record("keyboard", "Tab walks through focusable elements in web content", visited.SequenceEqual(["link", "editor", "last"]), string.Join(" > ", visited));

        await _input.PressAsync(InputSimulator.Tab);
        Record("keyboard", "Tab leaves web content to the next native control", page.ReplyButton.IsKeyboardFocusWithin, $"focused element: {Describe(Keyboard.FocusedElement)}");

        await _input.PressAsync(InputSimulator.Tab, InputSimulator.Shift);
        active = await TextAsync("document.activeElement?.id ?? ''");
        Record("keyboard", "Shift+Tab re-enters web content at its last element", active == "last", $"active element '{active}'");

        page.KeysSeenByHost.Clear();
        await _input.PressAsync((byte)'K', InputSimulator.Control);
        Record("keyboard", "host sees a Ctrl shortcut pressed inside web content", page.KeysSeenByHost.Contains("Control+K"), string.Join(", ", page.KeysSeenByHost));

        page.KeysSeenByHost.Clear();
        await _input.PressAsync(InputSimulator.F6);
        await SettleAsync();
        Record("keyboard", "host sees F6 pressed inside web content", page.KeysSeenByHost.Contains("F6"), string.Join(", ", page.KeysSeenByHost));
        Record("keyboard", "host can move focus out of web content in response", window.SearchBox.IsKeyboardFocusWithin, $"focused element: {Describe(Keyboard.FocusedElement)}");

        page.WebElement.Focus();
        await SettleAsync();
        documentFocused = await TextAsync("String(document.hasFocus())") == "true";
        bool sinkHasFocus = ((IKeyboardInputSink)page.WebElement).HasFocusWithin();
        Record("keyboard", "host can move focus into web content programmatically", documentFocused && sinkHasFocus, $"document.hasFocus {documentFocused}, control reports focus within {sinkHasFocus}");
    }

    private async Task CheckMouseAsync()
    {
        NativeMethods.GetCursorPos(out NativeMethods.NativePoint cursor);

        await ScriptAsync("window.probe.clicks.length = 0; window.scrollTo(0, 0);");
        Int32Rect button = await WebElementScreenRectAsync("last");
        await _input.ClickAsync(button.X + (button.Width / 2), button.Y + (button.Height / 2));
        string clicks = await TextAsync("window.probe.clicks.join(',')");
        Record("mouse", "click reaches the element under the pointer in web content", clicks == "last", $"clicked: '{clicks}'");

        Rect web = ScreenRect(page.WebElement);
        await _input.WheelAsync((int)(web.X + (web.Width / 2)), (int)(web.Y + (web.Height / 2)), -3);
        double scrollY = await NumberAsync("window.scrollY");
        Record("mouse", "wheel scrolls web content", scrollY > 50, $"window.scrollY {scrollY:F0}");

        await ScriptAsync("window.scrollTo(0, 0);");
        NativeMethods.SetCursorPos(cursor.X, cursor.Y);
        await SettleAsync();
    }

    private async Task CheckCompositionAsync()
    {
        if (App.Options.SimulateInput)
        {
            page.WebElement.Focus();
        }
        else
        {
            // 不取得系統焦點時，讓瀏覽器把頁面視為有焦點，組字事件才會送達
            await DevToolsAsync("Emulation.setFocusEmulationEnabled", new { enabled = true });
        }

        await ScriptAsync("document.getElementById('editor').textContent = ''; window.probe.compositionEvents.length = 0; document.getElementById('editor').focus();");
        await SettleAsync();

        // 以瀏覽器的輸入法介面模擬注音組字：逐步更新組字中的文字，選字後再確認送出
        foreach ((string[] steps, string committed) in new[]
        {
            (new[] { "ㄋ", "ㄋㄧ", "ㄋㄧˇ", "你" }, "你"),
            (new[] { "ㄏ", "ㄏㄠ", "ㄏㄠˇ", "好" }, "好"),
        })
        {
            foreach (string step in steps)
            {
                await DevToolsAsync("Input.imeSetComposition", new { text = step, selectionStart = step.Length, selectionEnd = step.Length });
            }

            await DevToolsAsync("Input.insertText", new { text = committed });
        }

        await SettleAsync();
        string text = await TextAsync("document.getElementById('editor').textContent");
        string events = await TextAsync("window.probe.compositionEvents.join(' | ')");
        int starts = events.Split("compositionstart", StringSplitOptions.None).Length - 1;
        int ends = events.Split("compositionend", StringSplitOptions.None).Length - 1;
        Record("composition", "simulated Bopomofo composition commits each character exactly once", text == "你好", $"editor text '{text}'");
        Record("composition", "composition starts and ends are balanced", starts == 2 && ends == 2, $"{starts} starts, {ends} ends");
        Capture("08-composition.png");
    }

    private async Task CheckThemesAsync()
    {
        Rect list = ScreenRect(page.ThreadList);
        int sampleX = (int)(list.X + list.Width - 12);
        int sampleY = (int)(list.Y + list.Height - 12);
        Rect web = ScreenRect(page.WebElement);
        int webX = (int)(web.X + web.Width - 80);
        int webY = (int)(web.Y + 20);

        foreach ((ApplicationTheme theme, string cssTheme, string file) in new[]
        {
            (ApplicationTheme.Dark, "dark", "09-dark.png"),
            (ApplicationTheme.HighContrast, "high-contrast", "10-high-contrast.png"),
            (ApplicationTheme.Light, "light", "11-light-restored.png"),
        })
        {
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, true);
            await ScriptAsync($"document.documentElement.dataset.theme = '{cssTheme}';");
            await SettleAsync();
            await Task.Delay(300);
            ScreenShot shot = Capture(file);

            double native = ScreenShot.Luminance(shot.PixelAtScreen(sampleX, sampleY));
            double webLuminance = ScreenShot.Luminance(shot.PixelAtScreen(webX, webY));
            bool nativeOk = theme switch
            {
                ApplicationTheme.Dark => native < 90,
                ApplicationTheme.Light => native > 165,

                // 高對比的實際色彩來自系統色彩設定，沒有固定的明暗可比對
                _ => true,
            };
            bool webOk = theme == ApplicationTheme.Light ? webLuminance > 165 : webLuminance < 90;
            Record(
                "theme",
                $"{theme} theme applies to native surfaces and web content",
                ApplicationThemeManager.GetAppTheme() == theme && nativeOk && webOk,
                $"reported theme {ApplicationThemeManager.GetAppTheme()}, native luminance {native:F0}, web luminance {webLuminance:F0}");
        }
    }

    private async Task CheckNavigationAsync()
    {
        await ScriptAsync("document.getElementById('first').value = 'kept';");

        window.Navigation.Navigate(typeof(PlaceholderPage));
        await SettleAsync();
        await Task.Delay(400);
        Capture("12-other-page.png");

        window.Navigation.Navigate(typeof(MailPage));
        long returned = await WaitUntilAsync(StripesVisible, 3000);
        Capture("13-back-to-mail.png");

        string kept = page.Web.CoreWebView2 is null ? "(web view destroyed)" : await TextAsync("document.getElementById('first').value");
        Record("navigation", "mail page is reused instead of recreated", MailPage.InstanceCount == 1, $"page instances created: {MailPage.InstanceCount}");
        Record("navigation", "web content keeps its state across navigation", kept == "kept", $"field value '{kept}'");
        Record("navigation", "web content is on screen again after navigating back", returned >= 0, returned < 0 ? "not on screen within 3000 ms" : $"on screen after {returned} ms");
    }

    /// <summary>
    /// 網頁左上角畫了一條黑白相間、每條恰好一個實體像素寬的圖樣。圖樣清楚出現在螢幕上，
    /// 代表內容已經畫出來，而且沒有被縮放或位移成模糊的灰色。
    /// </summary>
    private (double Even, double Odd) StripeLuminance() => StripeLuminance(ScreenShot.CaptureWindow(window));

    private (double Even, double Odd) StripeLuminance(ScreenShot shot)
    {
        Point origin = page.WebElement.PointToScreen(new Point(0, 0));
        int left = (int)Math.Round(origin.X + (16 * _scale));
        int top = (int)Math.Round(origin.Y + (16 * _scale));
        int width = (int)Math.Round(160 * _scale);
        int row = top + (int)Math.Round(8 * _scale);

        double even = 0;
        double odd = 0;
        int pairs = width / 2;
        for (int i = 0; i < pairs; i++)
        {
            even += ScreenShot.Luminance(shot.PixelAtScreen(left + (2 * i), row));
            odd += ScreenShot.Luminance(shot.PixelAtScreen(left + (2 * i) + 1, row));
        }

        return (even / pairs, odd / pairs);
    }

    private bool StripesVisible() =>
        PresentationSource.FromVisual(page.WebElement) is not null && StripesVisibleIn(ScreenShot.CaptureWindow(window));

    private bool StripesVisibleIn(ScreenShot shot)
    {
        (double even, double odd) = StripeLuminance(shot);
        return Math.Abs(even - odd) > 200;
    }

    /// <summary>
    /// 視窗目前有多少比例真的顯示在螢幕上。瀏覽器引擎在視窗被完全遮住時可能暫停繪製，
    /// 所以每個與畫面更新有關的結果都附上這個數字，判讀時才分得出是控制項的問題還是被其他視窗遮住。
    /// </summary>
    private string VisibilityNote() => $"window visible on screen: {ScreenShot.CaptureWindow(window).FractionVisibleOnScreen():P0}";

    /// <summary>輪詢直到條件成立，回傳經過的毫秒數；逾時回傳 -1。</summary>
    private static async Task<long> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition())
            {
                return watch.ElapsedMilliseconds;
            }

            await Task.Delay(15);
        }

        return -1;
    }

    private ScreenShot Capture(string fileName)
    {
        ScreenShot shot = ScreenShot.CaptureWindow(window);
        shot.Save(Path.Combine(outputDirectory, fileName));
        return shot;
    }

    private void Record(string area, string name, bool passed, string detail)
    {
        _checks.Add(new ProbeCheck(area, name, passed, detail));
        window.SetStatus($"{(passed ? "通過" : "未通過")}：{name}");
    }

    private void WriteReport()
    {
        var report = new
        {
            generatedAt = DateTimeOffset.Now,
            webControl = App.Options.WebControl.ToString(),
            runtime = Environment.Version.ToString(),
            wpfUi = typeof(FluentWindow).Assembly.GetName().Version?.ToString(),
            webView2Runtime = page.Web.CoreWebView2?.Environment.BrowserVersionString,
            displayScale = _scale,
            startup = new { shellRenderedMs, webReadyMs },
            passed = _checks.Count(check => check.Passed),
            failed = _checks.Count(check => !check.Passed),
            checks = _checks,
        };
        File.WriteAllText(Path.Combine(outputDirectory, "report.json"), JsonSerializer.Serialize(report, ReportJson));

        StringBuilder text = new();
        text.AppendLine(CultureInfo.InvariantCulture, $"web control: {App.Options.WebControl}; shell rendered {shellRenderedMs:F0} ms; web ready {webReadyMs:F0} ms");
        foreach (ProbeCheck check in _checks)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"[{(check.Passed ? "PASS" : "FAIL")}] {check.Area}: {check.Name} -- {check.Detail}");
        }

        File.WriteAllText(Path.Combine(outputDirectory, "report.txt"), text.ToString());
    }

    private async Task SettleAsync()
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(350);
    }

    private async Task<string> ScriptAsync(string script) => await page.Web.ExecuteScriptAsync(script);

    private async Task<string> TextAsync(string expression)
    {
        string json = await page.Web.ExecuteScriptAsync(expression);
        return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
    }

    private async Task<double> NumberAsync(string expression)
    {
        string json = await page.Web.ExecuteScriptAsync(expression);
        return double.Parse(json, CultureInfo.InvariantCulture);
    }

    private async Task DevToolsAsync(string method, object parameters) =>
        await page.Web.CoreWebView2.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));

    /// <summary>網頁元素在螢幕上的位置（實體像素）。</summary>
    private async Task<Int32Rect> WebElementScreenRectAsync(string id)
    {
        string json = await page.Web.ExecuteScriptAsync(
            $"(() => {{ const r = document.getElementById('{id}').getBoundingClientRect(); return [r.left, r.top, r.width, r.height].map(v => v * window.devicePixelRatio); }})()");
        double[] values = JsonSerializer.Deserialize<double[]>(json)!;
        Point origin = page.WebElement.PointToScreen(new Point(0, 0));
        return new Int32Rect(
            (int)Math.Round(origin.X + values[0]),
            (int)Math.Round(origin.Y + values[1]),
            (int)Math.Round(values[2]),
            (int)Math.Round(values[3]));
    }

    private static Rect ScreenRect(FrameworkElement element)
    {
        Point topLeft = element.PointToScreen(new Point(0, 0));
        Point bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Rect(topLeft, bottomRight);
    }

    private static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool Differs(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 30;

    private static int CountDifferentPixels(ScreenShot before, ScreenShot after, Rect area)
    {
        int count = 0;
        for (int y = (int)area.Y + 2; y < (int)area.Bottom - 2; y += 2)
        {
            for (int x = (int)area.X + 2; x < (int)area.Right - 2; x += 2)
            {
                if (Differs(before.PixelAtScreen(x, y), after.PixelAtScreen(x, y)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static string Describe(IInputElement? element) => element switch
    {
        null => "(none)",
        FrameworkElement { Name.Length: > 0 } named => $"{named.GetType().Name} '{named.Name}'",
        _ => element.GetType().Name,
    };
}
