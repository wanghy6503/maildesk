using System.IO;
using MailDesk.Presentation.Compose.Editor;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 編輯器瀏覽器的政策，在瀏覽器建立後、第一次導覽之前套用到一個 <see cref="CoreWebView2"/>：
/// <list type="bullet">
/// <item><description>設定：停用主機物件、開發者工具、瀏覽器的加速鍵（快捷鍵由命令系統處理）、指令碼對話框、狀態列、縮放、滑動導覽、內建錯誤頁、自動填入、密碼儲存與信譽檢查。
/// 預設的右鍵選單保持啟用，但只保留編輯與拼字建議的項目（<see cref="ComposeContextMenu"/>）。</description></item>
/// <item><description>請求：所有請求都經過 <see cref="ComposeAssets"/>，只有編輯器的資產與登記過的內嵌圖片會被提供，其他一律 403。</description></item>
/// <item><description>導覽：頂層只允許主機預期的那一次；框架只允許 <c>about:srcdoc</c> 與插入時的 <c>about:blank</c>（引文），其他一律取消。
/// 編輯器內的連結不開啟。</description></item>
/// <item><description>新視窗、下載、權限、螢幕擷取、外部協定、基本驗證與憑證錯誤一律拒絕。</description></item>
/// </list>
/// 只能在介面執行緒上使用。
/// </summary>
internal sealed class ComposeBrowserPolicy
{
    private readonly CoreWebView2 _core;
    private readonly ComposeAssets _assets;
    private readonly Func<string, string, ComposeEditorImage?> _images;
    private readonly ILogger _logger;
    private string? _expectedNavigation;

    public ComposeBrowserPolicy(CoreWebView2 core, ComposeAssets assets, Func<string, string, ComposeEditorImage?> images, ILogger logger)
    {
        _core = core;
        _assets = assets;
        _images = images;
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

    /// <summary>載入編輯器頁面；只有這一次頂層導覽會被允許。</summary>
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
        ComposeResponse response = _assets.Respond(request.Method, request.Uri, origin, _images);
        if (response.Refusal is { } refusal)
        {
            ComposeLog.RequestRefused(_logger, refusal, request.Method, args.ResourceContext);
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
        ComposeLog.TopLevelNavigationCancelled(_logger);
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (IsFrameDocument(args.Uri))
        {
            return;
        }

        args.Cancel = true;
        ComposeLog.FrameNavigationCancelled(_logger);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        // 標為已處理而不指定新視窗：視窗不會建立
        args.Handled = true;
        ComposeLog.NewWindowRefused(_logger);
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        IList<CoreWebView2ContextMenuItem> items = args.MenuItems;
        HashSet<int> kept = [.. ComposeContextMenu.Kept([.. items.Select(item => (item.Name, item.Kind == CoreWebView2ContextMenuItemKind.Separator))])];
        for (int index = items.Count - 1; index >= 0; index--)
        {
            if (!kept.Contains(index))
            {
                items.RemoveAt(index);
            }
        }

        // 沒有任何可用的項目時不顯示空的選單
        if (items.Count == 0)
        {
            args.Handled = true;
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        ComposeLog.DownloadRefused(_logger);
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        args.State = CoreWebView2PermissionState.Deny;
        args.Handled = true;
        ComposeLog.PermissionDenied(_logger, args.PermissionKind);
    }

    private void OnScreenCaptureStarting(object? sender, CoreWebView2ScreenCaptureStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        ComposeLog.ScreenCaptureRefused(_logger);
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
        ComposeLog.ExternalProtocolRefused(_logger);
    }

    private void OnBasicAuthenticationRequested(object? sender, CoreWebView2BasicAuthenticationRequestedEventArgs args)
    {
        args.Cancel = true;
        ComposeLog.BasicAuthenticationRefused(_logger);
    }

    private void OnServerCertificateErrorDetected(object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs args)
    {
        args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        ComposeLog.CertificateErrorRefused(_logger);
    }
}
