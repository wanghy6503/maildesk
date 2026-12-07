using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Interop;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Printing;
using MailDesk.Desktop.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Printing;

/// <summary>
/// 以產品的 <see cref="PrintHost"/> 列印的測試環境：閱讀區的瀏覽器環境（暫存的使用者資料夾、產品的本機黑洞），
/// 擁有者是只處理訊息的視窗（看不見、不能取得前景）。每個瀏覽器建立時記錄它的請求與政策的決定。
/// 結束時確認瀏覽器程序全部結束、暫存目錄可以刪除。所有成員都只能在 <see cref="RegionApp"/> 的執行緒上使用。
/// </summary>
/// <remarks>
/// 只為測試加上的瀏覽器參數與閱讀主機的測試相同：兩個保留網域對應到本機的假遠端伺服器、其他名稱一律解析失敗，
/// 所以若有連線繞過黑洞，會在假遠端伺服器留下紀錄。
/// </remarks>
internal sealed class PrintTestRun
{
    private static readonly IntPtr MessageOnlyParent = new(-3);
    private readonly List<Task> _exited = [];

    private PrintTestRun(string root, RemoteServer remote)
    {
        Root = root;
        Remote = remote;
        BlackHole = new LoopbackBlackHole();
        Owner = new HwndSource(new HwndSourceParameters("MailDesk print test owner") { ParentWindow = MessageOnlyParent, WindowStyle = 0 });
        WebRegionEnvironmentOptions options = ReaderBrowser.EnvironmentOptions(Path.Combine(root, "webview", "reader"), BlackHole.Port, CultureInfo.GetCultureInfo("zh-TW"));
        Environment = options with
        {
            AdditionalBrowserArguments = string.Join(
                ' ',
                options.AdditionalBrowserArguments,
                RegionWindow.OffscreenArguments,
                "--host-resolver-rules=\"MAP remote.example.com 127.0.0.1, MAP tracker.example.net 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost\"",
                "--disable-background-networking",
                "--disable-component-update",
                "--disable-domain-reliability"),
        };
        Host = new PrintHost(Environment, NullLogger.Instance);
        Host.BrowserCreated += (_, core) => Observe(core);
    }

    public string Root { get; }

    public RemoteServer Remote { get; }

    public LoopbackBlackHole BlackHole { get; }

    public HwndSource Owner { get; }

    public WebRegionEnvironmentOptions Environment { get; }

    public PrintHost Host { get; }

    public ConcurrentQueue<ServedRequest> Requests { get; } = new();

    public ConcurrentQueue<PolicyDecision> Decisions { get; } = new();

    /// <summary>每次載入完成時的文件標題。</summary>
    public ConcurrentQueue<string> Titles { get; } = new();

    public static Task RunAsync(Func<PrintTestRun, Task> test) => RegionApp.InvokeAsync(async _ =>
    {
        string root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"print-{System.Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await using var remote = new RemoteServer();
        var run = new PrintTestRun(root, remote);
        IReadOnlyList<string> problems;
        try
        {
            await test(run);
        }
        finally
        {
            problems = await run.CloseAsync();
        }

        Assert.Empty(problems);
    });

    private void Observe(CoreWebView2 core)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        core.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        _exited.Add(exited.Task);

        // 這些處理常式在列印主機的政策之後登記，只記錄政策的決定，不改變任何決定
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
        core.NavigationCompleted += (_, _) => Titles.Enqueue(core.DocumentTitle);
    }

    private async Task<IReadOnlyList<string>> CloseAsync()
    {
        Host.Dispose();
        Owner.Dispose();
        List<string> problems = [];
        try
        {
            await Task.WhenAll(_exited).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            problems.Add("a browser process did not exit within 30 seconds after the print host closed");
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
