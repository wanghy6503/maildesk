using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.DesignSystem.Overlays;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 一個含網頁區的測試視窗：左邊是測試自己放的 WPF 內容，右邊是網頁區，網頁區上方疊著一層示範用的遮罩。
/// 每個視窗使用自己的暫存使用者資料資料夾；<see cref="CloseAsync"/> 關閉視窗，確認這個視窗啟動的瀏覽器程序全部結束、
/// 資料夾可以刪除（沒有被鎖住）。
/// 視窗以不取得焦點的方式顯示在螢幕範圍之外，不影響正在使用電腦的人；畫面只以 <see cref="WindowPixels"/> 取得。
/// 所有成員都只能在 <see cref="RegionApp"/> 的執行緒上使用。
/// </summary>
internal sealed class RegionWindow
{
    /// <summary>
    /// 測試專用的瀏覽器參數：視窗在螢幕範圍之外，關閉遮蔽偵測與背景節流，瀏覽器才會照常繪製。
    /// 與色彩無關，不影響量測。
    /// </summary>
    public const string OffscreenArguments = "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding";

    public const double SideWidth = 160;

    private readonly ConcurrentDictionary<int, DateTime> _processes = new();
    private readonly List<CoreWebView2Environment> _environments = [];
    private readonly List<Task> _browserExits = [];

    private RegionWindow(string colorArguments)
    {
        UserDataFolder = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"region-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Options = new WebRegionEnvironmentOptions(UserDataFolder) { AdditionalBrowserArguments = $"{colorArguments} {OffscreenArguments}".Trim() };
        Region = CreateRegion();
        AutomationIds(Region, "TestWebRegion");

        Scrim = new Border { Visibility = Visibility.Collapsed };
        Scrim.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Surface.Scrim");
        Side = new Border { Width = SideWidth };

        Layout = new Grid();
        Layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Layout.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(Region, 1);
        Grid.SetColumn(Scrim, 1);
        Layout.Children.Add(Side);
        Layout.Children.Add(Region);
        Layout.Children.Add(Scrim);

        Window = new Window
        {
            Width = 760,
            Height = 480,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Content = Layout,
        };
        Window.SetResourceReference(Control.BackgroundProperty, "Md.Brush.Surface.Window");
    }

    public string UserDataFolder { get; }

    public WebRegionEnvironmentOptions Options { get; }

    public Window Window { get; }

    public Grid Layout { get; }

    public WebRegionControl Region { get; }

    /// <summary>網頁區左邊的 WPF 內容，寬 <see cref="SideWidth"/> DIP。</summary>
    public Border Side { get; }

    /// <summary>示範用的遮罩：與網頁區位於同一格，只靠 Z 順序疊在上方。</summary>
    public Border Scrim { get; }

    /// <summary>建立視窗但先不顯示，讓測試在顯示前設定網頁區或遮罩。</summary>
    /// <param name="colorArguments">與色彩有關的瀏覽器參數；空字串表示瀏覽器的預設行為。</param>
    public static RegionWindow Create(string colorArguments = WebRegionEnvironmentOptions.DefaultBrowserArguments) => new(colorArguments);

    /// <summary>
    /// 在淺色主題下建立視窗並執行測試；不論成敗都關閉視窗，測試本身成功時再確認瀏覽器程序全部結束、
    /// 使用者資料資料夾已刪除。
    /// </summary>
    public static Task RunAsync(Func<ThemeService, RegionWindow, Task> test, string colorArguments = WebRegionEnvironmentOptions.DefaultBrowserArguments) =>
        RegionApp.InvokeAsync(async theme =>
        {
            theme.Apply(AppearanceSettings.Default with { Theme = ThemePreference.Light });
            RegionWindow window = Create(colorArguments);
            IReadOnlyList<string> problems;
            try
            {
                await test(theme, window);
            }
            finally
            {
                problems = await window.CloseAsync();
            }

            Assert.Empty(problems);
        });

    /// <summary>一個完整的測試頁：沒有邊界，載入後把 <c>window.ready</c> 設為 true。</summary>
    public static string Page(string body, string style = "") =>
        $"<!doctype html><html><head><meta charset=\"utf-8\"><style>html,body{{margin:0;height:100%;overflow:hidden}}{style}</style></head>"
        + $"<body>{body}<script>window.ready = true;</script></body></html>";

    /// <summary>另一個使用相同環境選項（值相同、物件不同）的網頁區，並記錄它啟動的程序。</summary>
    public WebRegionControl CreateRegion()
    {
        var region = new WebRegionControl { EnvironmentOptions = Options with { } };
        region.CoreWebView2Initialized += (_, _) => Track(region.CoreWebView2!.Environment);
        return region;
    }

    public async Task ShowAsync()
    {
        Window.Show();
        await SettleAsync();
    }

    /// <summary>載入頁面，等到頁面回報 <c>window.ready</c> 為 true。</summary>
    public async Task LoadAsync(string html)
    {
        Region.NavigateToString(html);
        await WaitForReadyAsync();
    }

    public Task WaitForReadyAsync() =>
        WaitUntilAsync(async () => Region.CoreWebView2 is not null && await EvaluateAsync("window.ready === true") == "true", "the page reports ready");

    public async Task<string> EvaluateAsync(string script) =>
        await (Region.CoreWebView2 ?? throw new InvalidOperationException("The browser has not been created.")).ExecuteScriptAsync(script);

    public async Task<string> TextAsync(string expression) => JsonSerializer.Deserialize<string>(await EvaluateAsync(expression)) ?? string.Empty;

    /// <summary>經由視窗的覆蓋層協調者蓋住網頁區，再顯示遮罩；處置回傳的物件即關閉遮罩並釋放。</summary>
    public async Task<IDisposable> OpenScrimAsync()
    {
        IDisposable hold = await OverlayCoordinator.For(Window).CoverAsync();
        Scrim.Visibility = Visibility.Visible;
        return new Closer(() =>
        {
            Scrim.Visibility = Visibility.Collapsed;
            hold.Dispose();
        });
    }

    /// <summary>
    /// 等介面與系統合成器畫出最新的畫面再擷取：連續兩次相隔一小段時間的擷取完全相同，才視為畫面已經穩定，
    /// 避免取到介面還在更新途中的畫面。
    /// </summary>
    public async Task<WindowPixels> CaptureAsync()
    {
        await SettleAsync();
        WindowPixels previous = WindowPixels.Capture(Window);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(100);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            WindowPixels current = WindowPixels.Capture(Window);
            if (current.SameAs(previous) || watch.ElapsedMilliseconds > 5000)
            {
                return current;
            }

            previous = current;
        }
    }

    /// <summary>反覆擷取直到條件成立，回傳成立時的畫面與經過的毫秒數；逾時以描述失敗。</summary>
    public async Task<(WindowPixels Pixels, long Milliseconds)> CaptureUntilAsync(Func<WindowPixels, bool> condition, string description, int timeoutMilliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            WindowPixels pixels = WindowPixels.Capture(Window);
            if (condition(pixels))
            {
                return (pixels, watch.ElapsedMilliseconds);
            }

            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Timed out after {timeoutMilliseconds} ms waiting until {description}.");
            }

            await Task.Delay(30);
        }
    }

    /// <summary>關閉視窗並等待瀏覽器程序結束；回傳仍在執行的程序與無法刪除的資料夾。</summary>
    public async Task<IReadOnlyList<string>> CloseAsync()
    {
        TrackProcesses();
        Window.Close();
        List<string> problems = [];
        try
        {
            await Task.WhenAll(_browserExits).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            problems.Add("the browser process did not exit within 30 seconds after the window closed");
        }

        List<int> running = RunningTrackedProcesses();
        if (running.Count > 0)
        {
            problems.Add($"browser processes still running: {string.Join(", ", running)}");
        }

        for (int attempt = 0; Directory.Exists(UserDataFolder); attempt++)
        {
            try
            {
                Directory.Delete(UserDataFolder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    problems.Add($"the user data folder is still locked: {exception.Message}");
                    break;
                }

                await Task.Delay(250);
            }
        }

        return problems;
    }

    /// <summary>瀏覽器程序在指定的時間內全部結束。</summary>
    public async Task<bool> BrowsersExitedAsync(TimeSpan timeout)
    {
        try
        {
            await Task.WhenAll(_browserExits).WaitAsync(timeout);
            return RunningTrackedProcesses().Count == 0;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string description, int timeoutMilliseconds = 10000)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Timed out after {timeoutMilliseconds} ms waiting until {description}.");
            }

            await Task.Delay(50);
        }
    }

    public static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(200);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>資源字典中目前的色值。</summary>
    public static Color Token(string name) => (Color)Application.Current.FindResource("Md.Color." + name);

    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static bool Same(Color a, Color b, int tolerance = 0) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    private static void AutomationIds(FrameworkElement element, string id) =>
        System.Windows.Automation.AutomationProperties.SetAutomationId(element, id);

    private void Track(CoreWebView2Environment environment)
    {
        if (_environments.Contains(environment))
        {
            TrackProcesses();
            return;
        }

        _environments.Add(environment);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        environment.ProcessInfosChanged += (_, _) => TrackProcesses();
        _browserExits.Add(exited.Task);
        TrackProcesses();
    }

    private void TrackProcesses()
    {
        foreach (CoreWebView2Environment environment in _environments)
        {
            IReadOnlyList<CoreWebView2ProcessInfo> infos;
            try
            {
                infos = environment.GetProcessInfos();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // 這個環境的瀏覽器已經結束
                continue;
            }

            foreach (CoreWebView2ProcessInfo info in infos)
            {
                try
                {
                    using var process = Process.GetProcessById(info.ProcessId);
                    _processes.TryAdd(info.ProcessId, process.StartTime);
                }
                catch (ArgumentException)
                {
                    // 程序在列舉後立即結束
                }
            }
        }
    }

    /// <summary>這個視窗啟動、仍在執行的程序（以程序識別碼與啟動時間辨識，避免誤認重複使用的識別碼）。</summary>
    private List<int> RunningTrackedProcesses()
    {
        List<int> running = [];
        foreach ((int processId, DateTime startTime) in _processes)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (!process.HasExited && process.StartTime == startTime)
                {
                    running.Add(processId);
                }
            }
            catch (ArgumentException)
            {
                // 程序已不存在
            }
        }

        return running;
    }

    private sealed class Closer(Action close) : IDisposable
    {
        public void Dispose() => close();
    }
}
