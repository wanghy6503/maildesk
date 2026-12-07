using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Compose;
using MailDesk.Infrastructure.Reading;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.ComposeHosting;

/// <summary>
/// 以產品的 <see cref="ComposeEditorHost"/> 承載一個編輯器的測試視窗：暫存的設定檔目錄（編輯器的使用者資料夾在其中的 <c>webview/compose</c>）、
/// 產品的本機黑洞與記錄用的日誌。視窗以不取得焦點的方式顯示在螢幕範圍之外。關閉時確認瀏覽器程序全部結束、暫存目錄可以刪除。
/// 所有成員都只能在 <see cref="RegionApp"/> 的執行緒上使用。
/// </summary>
/// <remarks>
/// 只為測試在產品參數之後加上的瀏覽器參數：讓螢幕外的視窗照常繪製；把兩個保留網域對應到本機的假遠端伺服器、其他名稱一律解析失敗，
/// 所以若有連線繞過黑洞，會在假遠端伺服器留下紀錄而不是送到真實網路；關閉背景網路活動。
/// </remarks>
internal sealed class ComposeWindow
{
    private readonly ConcurrentDictionary<int, DateTime> _processes = new();
    private readonly List<(CoreWebView2Environment Environment, Task Exited)> _environments = [];

    private ComposeWindow(string root, string assets, RemoteServer remote, ThemeService? theme, CultureInfo language, bool spellcheck)
    {
        Root = root;
        Remote = remote;
        Theme = theme;
        BlackHole = new LoopbackBlackHole();
        Host = new ComposeEditorHost(
            new ComposeEditorHostOptions(Path.Combine(root, "profile", "webview", "compose"), assets, language, BlackHole.Port) { Spellcheck = () => spellcheck },
            theme,
            TimeProvider.System,
            Logger);
        Region = new WebRegionControl();
        View = Host.Attach(Region);
        Region.EnvironmentOptions = WithTestArguments(Region.EnvironmentOptions!);
        Region.CoreWebView2Initialized += (_, _) => Observe(Region.CoreWebView2!);
        Editor.Ready += (_, _) => ReadyCount++;
        Editor.PageLost += (_, e) => Losses.Add(e.Reason);
        Editor.Changed += (_, e) => Changes.Add(e);

        Before = new Button { Content = "before" };
        After = new Button { Content = "after" };
        Layout = new DockPanel();
        DockPanel.SetDock(Before, Dock.Top);
        DockPanel.SetDock(After, Dock.Bottom);
        Layout.Children.Add(Before);
        Layout.Children.Add(After);
        Layout.Children.Add(Region);
        Window = new Window
        {
            Width = 760,
            Height = 560,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Content = Layout,
        };
    }

    public string Root { get; }

    /// <summary>交給主機的主題服務；沒有使用主題時為 <see langword="null"/>。</summary>
    public ThemeService? Theme { get; }

    public RemoteServer Remote { get; }

    public LoopbackBlackHole BlackHole { get; }

    public RecordingLogger Logger { get; } = new();

    public ComposeEditorHost Host { get; }

    public ComposeEditorView View { get; }

    public IComposeEditor Editor => View.Editor;

    public WebRegionControl Region { get; }

    public Button Before { get; }

    public Button After { get; }

    public DockPanel Layout { get; }

    public Window Window { get; }

    public CoreWebView2 Core => Region.CoreWebView2 ?? throw new InvalidOperationException("The browser has not been created.");

    public int ReadyCount { get; private set; }

    public List<ComposeEditorPageLossReason> Losses { get; } = [];

    public List<ComposeEditorChange> Changes { get; } = [];

    public ConcurrentQueue<ServedRequest> Requests { get; } = new();

    public ConcurrentQueue<PolicyDecision> Decisions { get; } = new();

    /// <summary>右鍵選單在政策處理之後剩下的項目名稱（每次右鍵一組）。</summary>
    public ConcurrentQueue<string[]> ContextMenus { get; } = new();

    /// <summary>
    /// 建立視窗、顯示、開始一份草稿並等到編輯器就緒後執行測試；不論成敗都關閉視窗，測試本身成功時再確認清理的結果。
    /// </summary>
    /// <param name="test">測試。</param>
    /// <param name="assets">建立資產資料夾並傳回它；<see langword="null"/> 時使用測試用的編輯器頁面。</param>
    /// <param name="useTheme">把測試環境的主題服務交給主機（編輯器的外觀依它）。</param>
    /// <param name="format">第一份草稿的格式。</param>
    /// <param name="spellcheck">使用者的撰寫偏好中的拼字檢查。</param>
    public static Task RunAsync(Func<ComposeWindow, Task> test, Func<string, string>? assets = null, bool useTheme = false, ComposeEditorFormat format = ComposeEditorFormat.Html, bool spellcheck = true) =>
        RegionApp.InvokeAsync(async theme =>
        {
            string root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"compose-host-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            await using var remote = new RemoteServer();
            var window = new ComposeWindow(root, (assets ?? TestComposePage.Write)(root), remote, useTheme ? theme : null, CultureInfo.GetCultureInfo("zh-TW"), spellcheck);
            IReadOnlyList<string> problems;
            try
            {
                window.Editor.Start(format);
                window.Window.Show();
                await WaitUntilAsync(() => window.Editor.IsReady, "the compose editor is ready", 20000);
                await test(window);
            }
            finally
            {
                problems = await window.CloseAsync();
            }

            Assert.Empty(problems);
        });

    /// <summary>真實的編輯器頁面（網頁資產的建置輸出）。</summary>
    public static string BuiltEditor(string root) => WebAssets.GetZoneDirectory("editor");

    public static Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMilliseconds = 10000) =>
        ReaderWindow.WaitUntilAsync(condition, description, timeoutMilliseconds);

    public async Task<string> EvaluateAsync(string script) => await Core.ExecuteScriptAsync(script);

    public async Task<JsonElement> EvaluateJsonAsync(string script)
    {
        using var document = JsonDocument.Parse(await EvaluateAsync(script));
        return document.RootElement.Clone();
    }

    /// <summary>反覆執行一段傳回布林值的指令碼，直到它成立。</summary>
    public async Task WaitForScriptAsync(string script, string description, int timeoutMilliseconds = 10000)
    {
        var watch = Stopwatch.StartNew();
        while ((await EvaluateAsync(script)) != "true")
        {
            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Timed out after {timeoutMilliseconds} ms waiting until {description}.");
            }

            await Task.Delay(25);
        }
    }

    public Task<string> DevToolsAsync(string method, object parameters) =>
        Core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));

    /// <summary>以開發者工具協定的滑鼠事件按一下（不使用作業系統的輸入、不取得焦點）。</summary>
    public async Task ClickAsync(Point point, string button = "left")
    {
        await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x = point.X, y = point.Y });
        await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x = point.X, y = point.Y, button, clickCount = 1 });
        await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x = point.X, y = point.Y, button, clickCount = 1 });
    }

    private static WebRegionEnvironmentOptions WithTestArguments(WebRegionEnvironmentOptions options) => options with
    {
        AdditionalBrowserArguments = string.Join(
            ' ',
            options.AdditionalBrowserArguments,
            RegionWindow.OffscreenArguments,
            "--host-resolver-rules=\"MAP remote.example.com 127.0.0.1, MAP tracker.example.net 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost\"",
            "--disable-background-networking",
            "--disable-component-update",
            "--disable-domain-reliability",
            "--disable-background-timer-throttling"),
    };

    private void Observe(CoreWebView2 core)
    {
        Track(core.Environment);

        // 這些處理常式在編輯器主機的政策之後登記，只記錄政策的決定，不改變任何決定
        core.WebResourceRequested += (_, args) =>
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> header in args.Response?.Headers ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                headers[header.Key] = header.Value;
            }

            Requests.Enqueue(new ServedRequest(args.Request.Uri, args.Request.Method, args.ResourceContext.ToString(), args.Response?.StatusCode ?? -1, headers));
        };
        core.NavigationStarting += (_, args) => Decisions.Enqueue(new PolicyDecision("navigation", args.Uri, args.IsUserInitiated, args.Cancel ? "cancelled" : "allowed"));
        core.FrameNavigationStarting += (_, args) => Decisions.Enqueue(new PolicyDecision("frame-navigation", args.Uri, args.IsUserInitiated, args.Cancel ? "cancelled" : "allowed"));
        core.NewWindowRequested += (_, args) => Decisions.Enqueue(new PolicyDecision("new-window", args.Uri, args.IsUserInitiated, args.Handled && args.NewWindow is null ? "refused" : "opened"));
        core.DownloadStarting += (_, args) => Decisions.Enqueue(new PolicyDecision("download", args.DownloadOperation.Uri, false, args.Cancel ? "cancelled" : "started"));
        core.PermissionRequested += (_, args) => Decisions.Enqueue(new PolicyDecision("permission", args.PermissionKind.ToString(), args.IsUserInitiated, args.State.ToString()));
        core.ContextMenuRequested += (_, args) =>
        {
            ContextMenus.Enqueue([.. args.MenuItems.Select(item => item.Kind == CoreWebView2ContextMenuItemKind.Separator ? "-" : item.Name)]);

            // 測試不在使用者的桌面上顯示任何選單
            args.Handled = true;
        };
    }

    private void Track(CoreWebView2Environment environment)
    {
        if (_environments.All(entry => entry.Environment != environment))
        {
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
            environment.ProcessInfosChanged += (_, _) => TrackProcesses();
            _environments.Add((environment, exited.Task));
        }

        TrackProcesses();
    }

    private void TrackProcesses()
    {
        foreach ((CoreWebView2Environment environment, _) in _environments)
        {
            IReadOnlyList<CoreWebView2ProcessInfo> infos;
            try
            {
                infos = environment.GetProcessInfos();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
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

    private async Task<IReadOnlyList<string>> CloseAsync()
    {
        TrackProcesses();
        View.Dispose();
        Window.Close();
        List<string> problems = [];
        try
        {
            await Task.WhenAll(_environments.Select(entry => entry.Exited)).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            problems.Add("a browser process did not exit within 30 seconds after the window closed");
        }

        foreach ((int processId, DateTime startTime) in _processes)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (!process.HasExited && process.StartTime == startTime)
                {
                    problems.Add($"browser process still running: {processId}");
                }
            }
            catch (ArgumentException)
            {
                // 程序已不存在
            }
        }

        BlackHole.Dispose();
        for (int attempt = 0; Directory.Exists(Root); attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    problems.Add($"the temporary profile is still locked: {exception.Message}");
                    break;
                }

                await Task.Delay(250);
            }
        }

        return problems;
    }
}

/// <summary>記錄主機寫出的日誌（等級與訊息），用來確認被拒絕的訊息與請求有記錄。</summary>
internal sealed class RecordingLogger : ILogger<ComposeEditorHost>
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, formatter(state, exception)));
}
