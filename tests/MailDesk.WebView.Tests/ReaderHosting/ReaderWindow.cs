using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>主機回應的一個請求，在閱讀主機的政策決定之後記錄。</summary>
internal sealed record ServedRequest(string Uri, string Method, string ResourceContext, int Status, IReadOnlyDictionary<string, string> Headers);

/// <summary>一個瀏覽器事件與政策的決定，在政策處理之後記錄。</summary>
internal sealed record PolicyDecision(string Kind, string Uri, bool UserInitiated, string Decision);

/// <summary>
/// 以產品的 <see cref="ReaderHost"/> 承載一個閱讀頁的測試視窗：暫存的設定檔目錄（閱讀區的使用者資料夾在其中的 <c>webview/reader</c>）、
/// 產品的本機黑洞，以及記錄用的確認對話框、系統瀏覽器、剪貼簿與右鍵選單（不在桌面上顯示任何東西、不碰使用者的剪貼簿）。
/// 視窗以不取得焦點的方式顯示在螢幕範圍之外。關閉時確認瀏覽器程序全部結束、暫存目錄可以刪除。
/// 所有成員都只能在 <see cref="RegionApp"/> 的執行緒上使用。
/// </summary>
/// <remarks>
/// 只為測試在產品參數之後加上的瀏覽器參數：讓螢幕外的視窗照常繪製；把兩個保留網域對應到本機的假遠端伺服器、其他名稱一律解析失敗，
/// 所以若有連線繞過黑洞，會在假遠端伺服器留下紀錄而不是送到真實網路；關閉背景網路活動。
/// </remarks>
internal sealed class ReaderWindow
{
    private readonly ConcurrentDictionary<int, DateTime> _processes = new();
    private readonly List<(CoreWebView2Environment Environment, Task Exited)> _environments = [];

    private ReaderWindow(string root, string assets, RemoteServer remote, CultureInfo language, bool standalone, ReaderBridgeSchema? schema)
    {
        Root = root;
        Remote = remote;
        BlackHole = new LoopbackBlackHole();
        ContextMenu = new RecordingContextMenu();
        Clipboard = new RecordingClipboard();
        Host = new ReaderHost(
            new ReaderHostOptions(Path.Combine(root, "profile", "webview", "reader"), assets, language, BlackHole.Port),
            ContextMenu,
            Clipboard,
            NullLogger<ReaderHost>.Instance);

        // 獨立閱讀視窗的配置：主視窗的閱讀窗格先以同一個主機接上（自己的確認對話框），受測的頁面是之後的第二個
        if (standalone)
        {
            MainRegion = new WebRegionControl();
            MainPage = Host.Attach(
                MainRegion,
                TestTrustedPage.Schema,
                new LinkConfirmation(new ConfirmationService(MainConfirmations), Opener, Clipboard, new TrustedLinkDomains(Settings)));
            MainRegion.EnvironmentOptions = WithTestArguments(MainRegion.EnvironmentOptions!);
            MainRegion.CoreWebView2Initialized += (_, _) => Track(MainRegion.CoreWebView2!.Environment);
            MainWindow = OffscreenWindow(MainRegion);
        }

        Links = new LinkConfirmation(new ConfirmationService(Confirmations), Opener, Clipboard, new TrustedLinkDomains(Settings));

        Region = new WebRegionControl();
        Page = Host.Attach(Region, schema ?? TestTrustedPage.Schema, Links);
        Region.EnvironmentOptions = WithTestArguments(Region.EnvironmentOptions!);
        Region.CoreWebView2Initialized += (_, _) => Observe(Region.CoreWebView2!);
        Page.MessageReceived += (_, e) => Messages.Enqueue(e.Message);
        Page.MessageRejected += (_, e) => Rejections.Enqueue(e.Rejection);

        Layout = new Grid();
        Layout.Children.Add(Region);
        Window = OffscreenWindow(Layout);
    }

    /// <summary>獨立閱讀視窗的配置中，先接上同一個主機的主視窗閱讀頁；其他配置為 <see langword="null"/>。</summary>
    public ReaderPage? MainPage { get; }

    public WebRegionControl? MainRegion { get; }

    public Window? MainWindow { get; }

    /// <summary>主視窗閱讀頁的確認對話框；受測頁面的連結確認不應出現在這裡。</summary>
    public RecordingConfirmationPresenter MainConfirmations { get; } = new();

    public string Root { get; }

    public RemoteServer Remote { get; }

    public LoopbackBlackHole BlackHole { get; }

    public ReaderHost Host { get; }

    public ReaderPage Page { get; }

    public WebRegionControl Region { get; }

    public Grid Layout { get; }

    public Window Window { get; }

    public LinkConfirmation Links { get; }

    public RecordingConfirmationPresenter Confirmations { get; } = new();

    public RecordingOpener Opener { get; } = new();

    public RecordingClipboard Clipboard { get; }

    public RecordingContextMenu ContextMenu { get; }

    public InMemorySettingsStore Settings { get; } = new();

    public CoreWebView2 Core => Region.CoreWebView2 ?? throw new InvalidOperationException("The browser has not been created.");

    public ConcurrentQueue<ReaderMessage> Messages { get; } = new();

    public ConcurrentQueue<ReaderMessageRejection> Rejections { get; } = new();

    public ConcurrentQueue<ServedRequest> Requests { get; } = new();

    public ConcurrentQueue<PolicyDecision> Decisions { get; } = new();

    public ConcurrentQueue<(string Uri, CoreWebView2WebErrorStatus Status)> FrameCompletions { get; } = new();

    /// <summary>
    /// 建立視窗、顯示並等到頁面就緒後執行測試；不論成敗都關閉視窗，測試本身成功時再確認清理的結果。
    /// </summary>
    /// <param name="test">測試。</param>
    /// <param name="assets">資產資料夾；<see langword="null"/> 時使用測試用的受信任頁面。</param>
    /// <param name="language">介面語言；預設為台灣繁體中文。</param>
    /// <param name="standalone">
    /// 以獨立閱讀視窗的配置執行：主視窗的閱讀頁先以同一個主機接上並就緒，受測的頁面在另一個視窗、以自己的確認對話框接上。
    /// </param>
    /// <param name="schema">受測頁面的訊息種類；預設是測試用受信任頁面的，以建置好的閱讀頁測試時傳入產品的協定。</param>
    public static Task RunAsync(Func<ReaderWindow, Task> test, Func<string, string>? assets = null, CultureInfo? language = null, bool standalone = false, ReaderBridgeSchema? schema = null) =>
        RegionApp.InvokeAsync(async _ =>
        {
            string root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"reader-host-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            await using var remote = new RemoteServer();
            var window = new ReaderWindow(root, (assets ?? TestTrustedPage.Write)(root), remote, language ?? CultureInfo.GetCultureInfo("zh-TW"), standalone, schema);
            IReadOnlyList<string> problems;
            try
            {
                if (window.MainWindow is { } main)
                {
                    main.Show();
                    await WaitUntilAsync(() => window.MainPage!.IsReady, "the main window's reader page reports ready", 20000);
                }

                window.Window.Show();
                await WaitUntilAsync(() => window.Page.IsReady, "the reader page reports ready", 20000);
                await test(window);
            }
            finally
            {
                problems = await window.CloseAsync();
            }

            Assert.Empty(problems);
        });

    /// <summary>為另一個網頁區加上同樣的測試參數，並追蹤它的瀏覽器程序。</summary>
    public WebRegionControl AddRegion(WebRegionEnvironmentOptions options, string html)
    {
        var region = new WebRegionControl { EnvironmentOptions = WithTestArguments(options) };
        region.CoreWebView2Initialized += (_, _) => Track(region.CoreWebView2!.Environment);
        region.NavigateToString(html);
        Layout.Children.Add(region);
        return region;
    }

    public bool Post(string type, JsonObject? fields = null) => Page.Post(type, fields);

    public async Task<string> EvaluateAsync(string script) => await Core.ExecuteScriptAsync(script);

    public async Task<JsonElement> EvaluateJsonAsync(string script)
    {
        using var document = JsonDocument.Parse(await EvaluateAsync(script));
        return document.RootElement.Clone();
    }

    public Task<string> DevToolsAsync(string method, object parameters) =>
        Core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));

    /// <summary>受信任頁面中一個郵件框架的位置（CSS 像素）。</summary>
    public async Task<Rect> FrameRectAsync(string id)
    {
        JsonElement rect = await EvaluateJsonAsync(
            $"(() => {{ const r = document.querySelector('iframe[data-id=\"{id}\"]').getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; }})()");
        return new Rect(rect[0].GetDouble(), rect[1].GetDouble(), rect[2].GetDouble(), rect[3].GetDouble());
    }

    /// <summary>以開發者工具協定的滑鼠事件按一下（不使用作業系統的輸入、不取得焦點）。</summary>
    public async Task ClickAsync(Point point, string button = "left", int clickCount = 1)
    {
        await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x = point.X, y = point.Y });
        for (int count = 1; count <= clickCount; count++)
        {
            await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x = point.X, y = point.Y, button, clickCount = count });
            await DevToolsAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x = point.X, y = point.Y, button, clickCount = count });
        }
    }

    public IReadOnlyList<ReaderMessage> MessagesOfType(string type) => [.. Messages.Where(message => message.Type == type)];

    public static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMilliseconds = 10000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Timed out after {timeoutMilliseconds} ms waiting until {description}.");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>送出一個討論串並等每個框架都載入。</summary>
    public async Task ShowAsync(params (string Id, string Html, int Height)[] mails)
    {
        int loaded = MessagesOfType("frameLoaded").Count;
        Assert.True(Post("show", TestTrustedPage.Show(mails)), "The page did not accept a message.");
        await WaitUntilAsync(() => MessagesOfType("frameLoaded").Count >= loaded + mails.Length, "every mail frame loads", 20000);
    }

    /// <summary>不取得焦點、顯示在螢幕範圍之外的視窗。</summary>
    private static Window OffscreenWindow(UIElement content) => new()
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
        Content = content,
    };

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

        // 這些處理常式在閱讀主機的政策之後登記，只記錄政策的決定，不改變任何決定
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
        core.FrameNavigationCompleted += (_, args) => FrameCompletions.Enqueue((core.Source, args.WebErrorStatus));
        core.NewWindowRequested += (_, args) => Decisions.Enqueue(new PolicyDecision("new-window", args.Uri, args.IsUserInitiated, args.Handled && args.NewWindow is null ? "refused" : "opened"));
        core.DownloadStarting += (_, args) => Decisions.Enqueue(new PolicyDecision("download", args.DownloadOperation.Uri, false, args.Cancel ? "cancelled" : "started"));
        core.PermissionRequested += (_, args) => Decisions.Enqueue(new PolicyDecision("permission", args.PermissionKind.ToString(), args.IsUserInitiated, args.State.ToString()));
        core.ContextMenuRequested += (_, args) => Decisions.Enqueue(new PolicyDecision(
            "context-menu",
            args.ContextMenuTarget.Kind.ToString(),
            false,
            string.Create(CultureInfo.InvariantCulture, $"{(args.Handled ? "handled" : "default")} at {args.Location.X},{args.Location.Y}")));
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
        Window.Close();
        MainWindow?.Close();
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
