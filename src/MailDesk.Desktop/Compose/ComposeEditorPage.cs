using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Compose.Editor;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 以一個網頁區承載編輯器頁面（<see cref="IComposeEditorPage"/> 的 WebView2 實作）：每次建立瀏覽器時套用編輯器的政策，
/// 依連線的要求以工作階段載入頁面，只接受編輯器頁面自己送來的訊息，並取得拖入檔案的路徑。
/// </summary>
/// <remarks>
/// 瀏覽器的事件處理常式執行期間瀏覽器被阻塞，所以收到的訊息與程序失效都排到處理常式結束之後才交給連線（依收到的順序）；
/// 檔案物件只在處理常式中有效，路徑在那裡先取出。只能在介面執行緒上使用。
/// </remarks>
internal sealed class ComposeEditorPage : IComposeEditorPage
{
    private readonly WebRegion _region;
    private readonly ComposeAssets _assets;
    private readonly Func<string, string, ComposeEditorImage?> _images;
    private readonly ILogger _logger;
    private CoreWebView2? _core;
    private ComposeBrowserPolicy? _policy;
    private bool _detached;

    public ComposeEditorPage(WebRegion region, WebRegionEnvironmentOptions environment, ComposeAssets assets, Func<string, string, ComposeEditorImage?> images, ILogger logger)
    {
        _region = region;
        _assets = assets;
        _images = images;
        _logger = logger;
        region.EnvironmentOptions = environment;
        region.CoreWebView2Initialized += OnBrowserCreated;
        region.Unloaded += OnRegionUnloaded;
    }

    public event EventHandler? Available;

    public event EventHandler<ComposeEditorPageLost>? Lost;

    public event EventHandler<ComposeEditorPageMessage>? MessageReceived;

    public bool IsAvailable => _policy is not null;

    public void Load(string session) => _policy?.Navigate($"{ComposeBrowser.Origin}{ComposeBrowser.PagePath}?session={session}");

    public bool Post(string json)
    {
        if (_core is not { } core || _policy is null || !IsEditorDocument(core.Source))
        {
            return false;
        }

        try
        {
            core.PostWebMessageAsJson(json);
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            // 瀏覽器正在關閉
            return false;
        }
    }

    public void FocusContent() => _region.FocusContent();

    /// <summary>不再接收網頁區與瀏覽器的事件。瀏覽器的政策保留，網頁區之後仍不能導覽或對外連線。</summary>
    public void Detach()
    {
        _detached = true;
        _region.CoreWebView2Initialized -= OnBrowserCreated;
        _region.Unloaded -= OnRegionUnloaded;
        if (_core is { } core)
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            core.ProcessFailed -= OnProcessFailed;
        }

        _core = null;
        _policy = null;
    }

    private static bool IsEditorDocument(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.IdnHost, ComposeBrowser.HostName, StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0;

    private void OnBrowserCreated(object? sender, EventArgs e)
    {
        if (_region.CoreWebView2 is not { } core)
        {
            return;
        }

        _policy = new ComposeBrowserPolicy(core, _assets, _images, _logger);
        core.WebMessageReceived += OnWebMessageReceived;
        core.ProcessFailed += OnProcessFailed;
        _core = core;
        Available?.Invoke(this, EventArgs.Empty);
    }

    private void OnRegionUnloaded(object sender, RoutedEventArgs e)
    {
        if (_core is null)
        {
            return;
        }

        _core.WebMessageReceived -= OnWebMessageReceived;
        _core.ProcessFailed -= OnProcessFailed;
        _core = null;
        _policy = null;
        Lost?.Invoke(this, new ComposeEditorPageLost(ComposeEditorPageLossReason.Unloaded));
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!ReferenceEquals(sender, _core))
        {
            return;
        }

        if (!IsEditorDocument(args.Source))
        {
            ComposeLog.UntrustedMessageIgnored(_logger);
            return;
        }

        string json = args.WebMessageAsJson;
        List<string> paths = [];
        if (args.AdditionalObjects is { Count: > 0 } objects)
        {
            foreach (object? item in objects)
            {
                if (item is CoreWebView2File file && !string.IsNullOrEmpty(file.Path))
                {
                    paths.Add(file.Path);
                }
            }
        }

        CoreWebView2 core = _core!;
        Later(() =>
        {
            if (ReferenceEquals(core, _core))
            {
                MessageReceived?.Invoke(this, new ComposeEditorPageMessage(json, paths));
            }
        });
    }

    /// <summary>
    /// 渲染程序結束時頁面的內容已經消失：通知連線，之後以新的工作階段重新載入。
    /// 整個瀏覽器程序結束時這個瀏覽器已經不能使用，要等網頁區重新載入才會再建立。
    /// 沒有回應只記錄：頁面可能恢復，重新載入會丟掉還沒保存的內容。其他程序（GPU、引文框架等）的失效不影響編輯器。
    /// </summary>
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args)
    {
        CoreWebView2ProcessFailedKind kind = args.ProcessFailedKind;
        ComposeLog.ProcessFailed(_logger, kind);
        if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            Later(() =>
            {
                _core = null;
                _policy = null;
                Lost?.Invoke(this, new ComposeEditorPageLost(ComposeEditorPageLossReason.BrowserExited));
            });
        }
        else if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            Later(() =>
            {
                if (_policy is null)
                {
                    return;
                }

                Lost?.Invoke(this, new ComposeEditorPageLost(ComposeEditorPageLossReason.ProcessFailed));
                Available?.Invoke(this, EventArgs.Empty);
            });
        }
    }

    /// <summary>瀏覽器的事件處理常式執行期間瀏覽器被阻塞；交給連線的工作排到處理常式結束之後。</summary>
    private void Later(Action action) => _region.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
    {
        if (!_detached)
        {
            action();
        }
    });
}
