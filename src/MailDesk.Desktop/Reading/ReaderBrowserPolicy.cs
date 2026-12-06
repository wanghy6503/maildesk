using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Reading;

/// <summary>瀏覽器回報、要交給連結處理的一個連結。</summary>
/// <param name="Address">網址，原樣（瀏覽器回報的字串）。</param>
/// <param name="IsUserInitiated">由使用者的動作引發。</param>
/// <param name="LinkText">連結的文字；框架導覽與新視窗要求拿不到，為 <see langword="null"/>。</param>
internal sealed record ReaderLink(string Address, bool IsUserInitiated, string? LinkText);

/// <summary>瀏覽器回報的一次右鍵：選單的項目、位置（裝置無關單位，相對於網頁區左上角）與選取的文字（沒有時為 <see langword="null"/>）。</summary>
internal sealed record ReaderContextMenuRequest(IReadOnlyList<ReaderMenuItem> Items, System.Drawing.Point Location, string? Selection = null);

/// <summary>
/// 閱讀區瀏覽器的政策，在瀏覽器建立後、第一次導覽之前套用到一個 <see cref="CoreWebView2"/>：
/// <list type="bullet">
/// <item><description>設定：停用主機物件、開發者工具、瀏覽器的加速鍵（快捷鍵由命令系統處理）、指令碼對話框、狀態列、縮放、滑動導覽、內建錯誤頁、自動填入、密碼儲存與信譽檢查。
/// 預設的右鍵選單保持啟用：停用時右鍵事件完全不觸發，而且設定要到下一次導覽才生效；右鍵事件一律標為已處理，改以原生選單呈現。</description></item>
/// <item><description>請求：所有請求都經過 <see cref="ReaderAssets"/>，資產以外一律 403。</description></item>
/// <item><description>導覽：頂層只允許主機預期的那一次；框架只允許 <c>about:srcdoc</c> 與插入時的 <c>about:blank</c>，其他一律取消，
/// 使用者引發的交給連結處理。框架的導覽只在瀏覽器層級的事件處理：另外訂閱個別框架的導覽事件而沒有在那裡也取消時，這裡的取消會失效。</description></item>
/// <item><description>新視窗一律不開（使用者引發的交給連結處理）；下載、權限、螢幕擷取、外部協定、基本驗證與憑證錯誤一律拒絕。</description></item>
/// </list>
/// 只能在介面執行緒上使用。
/// </summary>
internal sealed class ReaderBrowserPolicy
{
    private readonly CoreWebView2 _core;
    private readonly ReaderAssets _assets;
    private readonly ILogger _logger;
    private string? _expectedNavigation;

    public ReaderBrowserPolicy(CoreWebView2 core, ReaderAssets assets, ILogger logger)
    {
        _core = core;
        _assets = assets;
        _logger = logger;

        CoreWebView2Settings settings = core.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        // 信譽檢查會把造訪的網址送到外部服務
        settings.IsReputationCheckingRequired = false;

        // 篩選條件必須在第一次導覽之前加上，才收得到所有請求
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += OnPermissionRequested;
        core.ScreenCaptureStarting += OnScreenCaptureStarting;
        core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        core.BasicAuthenticationRequested += OnBasicAuthenticationRequested;
        core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
    }

    /// <summary>使用者引發的框架導覽或新視窗要求被取消，交給連結處理。在瀏覽器的事件處理常式中引發，接收端不得在其中呼叫瀏覽器。</summary>
    public event EventHandler<ReaderLink>? LinkActivated;

    /// <summary>使用者按了右鍵，瀏覽器的選單已被抑制。在瀏覽器的事件處理常式中引發，接收端不得在其中呼叫瀏覽器。</summary>
    public event EventHandler<ReaderContextMenuRequest>? ContextMenuRequested;

    /// <summary>載入受信任頁面；只有這一次頂層導覽會被允許。</summary>
    public void Navigate(string uri)
    {
        _expectedNavigation = uri;
        _core.Navigate(uri);
    }

    private static bool IsFrameDocument(string uri)
    {
        string document = uri.Split('#', 2)[0];
        return document is "about:srcdoc" or "about:blank";
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        CoreWebView2WebResourceRequest request = args.Request;
        string? origin = request.Headers.Contains("Origin") ? request.Headers.GetHeader("Origin") : null;
        ReaderAssetResponse response = _assets.Respond(request.Method, request.Uri, origin);
        if (response.Refusal is { } refusal)
        {
            ReaderLog.RequestRefused(_logger, refusal, request.Method, args.ResourceContext);
        }

        args.Response = _core.Environment.CreateWebResourceResponse(
            new MemoryStream(response.Content, writable: false), response.StatusCode, response.ReasonPhrase, response.Headers);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_expectedNavigation is not null && args.Uri == _expectedNavigation)
        {
            _expectedNavigation = null;
            return;
        }

        args.Cancel = true;
        ReaderLog.TopLevelNavigationCancelled(_logger);
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (IsFrameDocument(args.Uri))
        {
            return;
        }

        args.Cancel = true;
        if (args.IsUserInitiated)
        {
            LinkActivated?.Invoke(this, new ReaderLink(args.Uri, IsUserInitiated: true, LinkText: null));
        }
        else
        {
            ReaderLog.FrameNavigationCancelled(_logger);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        // 標為已處理而不指定新視窗：視窗不會建立，頁面得到的是立即關閉的空視窗
        args.Handled = true;
        if (args.IsUserInitiated)
        {
            LinkActivated?.Invoke(this, new ReaderLink(args.Uri, IsUserInitiated: true, LinkText: null));
        }
        else
        {
            ReaderLog.NewWindowRefused(_logger);
        }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        args.Handled = true;
        CoreWebView2ContextMenuTarget target = args.ContextMenuTarget;
        string? selection = target.HasSelection ? target.SelectionText : null;
        IReadOnlyList<ReaderMenuItem> items = ReaderContextMenu.ItemsFor(
            target.HasLinkUri ? target.LinkUri : null,
            target.HasLinkText ? target.LinkText : null,
            selection);
        ContextMenuRequested?.Invoke(this, new ReaderContextMenuRequest(items, args.Location, selection));
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        ReaderLog.DownloadRefused(_logger);
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        args.State = CoreWebView2PermissionState.Deny;
        args.Handled = true;
        ReaderLog.PermissionDenied(_logger, args.PermissionKind);
    }

    private void OnScreenCaptureStarting(object? sender, CoreWebView2ScreenCaptureStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        ReaderLog.ScreenCaptureRefused(_logger);
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
        ReaderLog.ExternalProtocolRefused(_logger);
    }

    private void OnBasicAuthenticationRequested(object? sender, CoreWebView2BasicAuthenticationRequestedEventArgs args)
    {
        args.Cancel = true;
        ReaderLog.BasicAuthenticationRefused(_logger);
    }

    private void OnServerCertificateErrorDetected(object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs args)
    {
        args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        ReaderLog.CertificateErrorRefused(_logger);
    }
}
