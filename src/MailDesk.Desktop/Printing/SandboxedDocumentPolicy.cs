using System.IO;
using MailDesk.Desktop.Reading;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Printing;

/// <summary>主機提供給沙箱瀏覽器的一份內容。</summary>
/// <param name="Content">內容。</param>
/// <param name="ContentType">回應的 <c>Content-Type</c>。</param>
/// <param name="ContentSecurityPolicy">文件的內容安全政策（以回應標頭送出）；不是文件時為 <see langword="null"/>。</param>
internal sealed record SandboxedContent(byte[] Content, string ContentType, string? ContentSecurityPolicy = null);

/// <summary>
/// 只顯示主機提供的一份內容的瀏覽器（列印主機與 PDF 預覽主機）的政策，在瀏覽器建立後、第一次導覽之前套用：
/// <list type="bullet">
/// <item><description>設定：停用指令碼、網頁訊息、主機物件、開發者工具、預設右鍵選單、瀏覽器的加速鍵、指令碼對話框、狀態列、縮放、
/// 滑動導覽、內建錯誤頁、自動填入、密碼儲存與信譽檢查。</description></item>
/// <item><description>請求：所有請求都經過主機；只有建構時傳入的回應函式傳回內容的請求得到 200，其他一律 403。
/// 回應都帶 <c>X-Content-Type-Options: nosniff</c>、<c>Cache-Control: no-store</c>、<c>Referrer-Policy: no-referrer</c>。</description></item>
/// <item><description>導覽：頂層只允許主機預期的那一次；之後使用者引發的導覽與新視窗要求取消並交給連結處理，其他取消。
/// 框架的導覽只允許 <see cref="AllowsFrame"/> 接受的。</description></item>
/// <item><description>下載、權限、螢幕擷取、外部協定、基本驗證與憑證錯誤一律拒絕。</description></item>
/// </list>
/// 瀏覽器使用閱讀區的環境，所以所有對外連線都送到本機黑洞。只能在介面執行緒上使用。
/// </summary>
internal sealed partial class SandboxedDocumentPolicy
{
    private const string CommonHeaders = "X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer";

    private readonly CoreWebView2 _core;
    private readonly Func<string, string, SandboxedContent?> _respond;
    private readonly ILogger _logger;
    private string? _expectedNavigation;

    /// <param name="core">剛建立、尚未導覽的瀏覽器。</param>
    /// <param name="respond">依請求的方法與網址決定內容；不提供時傳回 <see langword="null"/>（回應 403）。</param>
    /// <param name="logger">只記錄種類，不記錄網址與內容。</param>
    public SandboxedDocumentPolicy(CoreWebView2 core, Func<string, string, SandboxedContent?> respond, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(respond);
        ArgumentNullException.ThrowIfNull(logger);
        _core = core;
        _respond = respond;
        _logger = logger;

        CoreWebView2Settings settings = core.Settings;
        settings.IsScriptEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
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
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += OnPermissionRequested;
        core.ScreenCaptureStarting += OnScreenCaptureStarting;
        core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        core.BasicAuthenticationRequested += OnBasicAuthenticationRequested;
        core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
    }

    /// <summary>使用者引發的導覽或新視窗要求被取消，交給連結處理。在瀏覽器的事件處理常式中引發，接收端不得在其中呼叫瀏覽器。</summary>
    public event EventHandler<ReaderLink>? LinkActivated;

    /// <summary>允許的框架導覽（網址）；預設一律不允許。</summary>
    public Func<string, bool> AllowsFrame { get; init; } = _ => false;

    /// <summary>
    /// 文件之後的頂層導覽與新視窗要求一律視為使用者按下連結（取消後交給連結處理）。給瀏覽器元件內建的 PDF 檢視器用：
    /// 檢視器以自己的指令碼前往連結，瀏覽器回報的導覽不標為使用者引發；連結處理一律先請使用者確認，所以不會自動開啟任何網址。
    /// </summary>
    public bool ReportsNavigationsAsLinks { get; init; }

    /// <summary>載入主機的內容；只有這一次頂層導覽會被允許。</summary>
    public void Navigate(string uri)
    {
        _expectedNavigation = uri;
        _core.Navigate(uri);
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        CoreWebView2WebResourceRequest request = args.Request;
        SandboxedContent? content = _respond(request.Method, request.Uri);
        if (content is null)
        {
            RequestRefused(_logger, request.Method, args.ResourceContext);
            args.Response = _core.Environment.CreateWebResourceResponse(new MemoryStream([], writable: false), 403, "Forbidden", CommonHeaders);
            return;
        }

        string headers = $"Content-Type: {content.ContentType}\r\n{CommonHeaders}";
        if (content.ContentSecurityPolicy is { } policy)
        {
            headers += $"\r\nContent-Security-Policy: {policy}";
        }

        args.Response = _core.Environment.CreateWebResourceResponse(new MemoryStream(content.Content, writable: false), 200, "OK", headers);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_expectedNavigation is not null && args.Uri == _expectedNavigation)
        {
            _expectedNavigation = null;
            return;
        }

        args.Cancel = true;
        if (args.IsUserInitiated || ReportsNavigationsAsLinks)
        {
            LinkActivated?.Invoke(this, new ReaderLink(args.Uri, IsUserInitiated: true, LinkText: null));
        }
        else
        {
            NavigationCancelled(_logger);
        }
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (AllowsFrame(args.Uri))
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
            NavigationCancelled(_logger);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        // 標為已處理而不指定新視窗：視窗不會建立
        args.Handled = true;
        if (args.IsUserInitiated || ReportsNavigationsAsLinks)
        {
            LinkActivated?.Invoke(this, new ReaderLink(args.Uri, IsUserInitiated: true, LinkText: null));
        }
        else
        {
            Refused(_logger, "new window");
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        Refused(_logger, "download");
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        args.State = CoreWebView2PermissionState.Deny;
        args.Handled = true;
        Refused(_logger, "permission");
    }

    private void OnScreenCaptureStarting(object? sender, CoreWebView2ScreenCaptureStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
        Refused(_logger, "screen capture");
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
        Refused(_logger, "external protocol");
    }

    private void OnBasicAuthenticationRequested(object? sender, CoreWebView2BasicAuthenticationRequestedEventArgs args)
    {
        args.Cancel = true;
        Refused(_logger, "basic authentication");
    }

    private void OnServerCertificateErrorDetected(object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs args)
    {
        args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        Refused(_logger, "certificate error");
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Refused a request from a sandboxed document browser ({Method}, {ResourceContext})")]
    private static partial void RequestRefused(ILogger logger, string method, CoreWebView2WebResourceContext resourceContext);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled a navigation that a sandboxed document browser did not start")]
    private static partial void NavigationCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a {Kind} in a sandboxed document browser")]
    private static partial void Refused(ILogger logger, string kind);
}
