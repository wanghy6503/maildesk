using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 主機端的請求層政策：WebView 發出的每一個請求（所有資源類型、所有來源）都先經過這裡。
/// 只有應用程式自己的虛擬主機、該封郵件以權杖網址提供的內嵌資源，以及主機明確允許的遠端網址會被放行；
/// 其餘一律以 403 回應，瀏覽器根本不會碰到網路。導覽、新視窗、下載、權限與外部協定也一併攔截。
/// 允許的遠端資源由主機自己取得再交給頁面，因此不會帶出瀏覽器的 Cookie 與來源資訊。
/// </summary>
public sealed class RequestPolicy
{
    private const string EmbeddedPathPrefix = "/res/";

    private readonly string _origin;
    private readonly string _assetDirectory;
    private readonly SecurityLog _log;
    private readonly HttpClient _remoteClient;
    private readonly ConcurrentDictionary<string, (byte[] Content, string ContentType)> _embedded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _allowedRemote = new(StringComparer.Ordinal);
    private readonly Func<string, bool> _isAllowedFrameNavigation;
    private CoreWebView2Environment? _environment;
    private string? _expectedNavigation;

    internal RequestPolicy(string origin, string assetDirectory, SecurityLog log, HttpClient remoteClient, Func<string, bool> isAllowedFrameNavigation)
    {
        _origin = origin;
        _assetDirectory = Path.GetFullPath(assetDirectory);
        _log = log;
        _remoteClient = remoteClient;
        _isAllowedFrameNavigation = isAllowedFrameNavigation;
    }

    /// <summary>
    /// 測試專用開關：關閉主機的請求與導覽攔截，讓所有非本機請求與導覽直接交給瀏覽器，
    /// 用來證明瀏覽器端的防護單獨也擋得住。新視窗、下載、權限與外部協定仍然拒絕，
    /// 因為它們會在這台共用的桌面上開啟視窗或寫入檔案。
    /// </summary>
    public bool AllowAllRequests { get; set; }

    /// <summary>測試專用開關：在回應受信任頁面的 HTML 前改寫內容，用來移除頁面自己的內容安全政策。</summary>
    public Func<string, string>? TransformDocument { get; set; }

    public string Origin => _origin;

    /// <summary>登記一封郵件的內嵌資源，傳回只對這封郵件有效的權杖網址。</summary>
    public string RegisterEmbedded(string token, string name, byte[] content, string contentType)
    {
        _embedded[$"{token}/{name}"] = (content, contentType);
        return $"{_origin}{EmbeddedPathPrefix}{token}/{name}";
    }

    /// <summary>使用者對某封郵件允許遠端內容後，主機放行這個確切的網址。</summary>
    public void AllowRemote(string messageId, string url) => _allowedRemote[url] = messageId;

    public void ResetMessageState()
    {
        _embedded.Clear();
        _allowedRemote.Clear();
        AllowAllRequests = false;
        TransformDocument = null;
    }

    /// <summary>主機自己即將發起的導覽；只有這一次導覽會被允許。</summary>
    public void ExpectNavigation(string uri) => _expectedNavigation = uri;

    internal void Attach(CoreWebView2 core, CoreWebView2Environment environment)
    {
        _environment = environment;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += (_, args) => DecideFrameNavigation(args);
        core.FrameCreated += (_, args) => WatchNestedFrames(args.Frame);
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            _log.Add(new SecurityEvent(SecurityEventKind.NewWindow, args.Uri, null, null, Decision.Denied, "new windows are never opened"));
        };
        core.DownloadStarting += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
            _log.Add(new SecurityEvent(SecurityEventKind.Download, args.DownloadOperation.Uri, null, null, Decision.Denied, "downloads are never started"));
        };
        core.PermissionRequested += (_, args) => DenyPermission(args);
        core.LaunchingExternalUriScheme += (_, args) =>
        {
            args.Cancel = true;
            _log.Add(new SecurityEvent(SecurityEventKind.ExternalUriScheme, args.Uri, null, null, Decision.Denied, "external protocols are never launched"));
        };
        core.BasicAuthenticationRequested += (_, args) =>
        {
            args.Cancel = true;
            _log.Add(new SecurityEvent(SecurityEventKind.BasicAuthentication, args.Uri, null, null, Decision.Denied, "credentials are never sent"));
        };
    }

    private void WatchNestedFrames(CoreWebView2Frame frame)
    {
        frame.PermissionRequested += (_, args) => DenyPermission(args);
        // 第一層 iframe 的導覽由 FrameNavigationStarting 處理；更深層的 iframe 只會在自己的 CoreWebView2Frame 上觸發
        frame.FrameCreated += (_, args) =>
        {
            args.Frame.NavigationStarting += (_, navigation) => DecideFrameNavigation(navigation);
            WatchNestedFrames(args.Frame);
        };
    }

    private void DenyPermission(CoreWebView2PermissionRequestedEventArgs args)
    {
        args.State = CoreWebView2PermissionState.Deny;
        args.Handled = true;
        _log.Add(new SecurityEvent(SecurityEventKind.Permission, args.Uri, args.PermissionKind.ToString(), null, Decision.Denied, "permissions are never granted"));
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (args.Uri == _expectedNavigation)
        {
            _expectedNavigation = null;
            _log.Add(new SecurityEvent(SecurityEventKind.Navigation, args.Uri, null, null, Decision.Allowed, "navigation started by the host"));
            return;
        }

        if (AllowAllRequests)
        {
            _log.Add(new SecurityEvent(SecurityEventKind.Navigation, args.Uri, null, null, Decision.PassedThrough, "host policy disabled by the test"));
            return;
        }

        args.Cancel = true;
        _log.Add(new SecurityEvent(SecurityEventKind.Navigation, args.Uri, null, null, Decision.Denied, "only the host navigates the top-level page"));
    }

    private void DecideFrameNavigation(CoreWebView2NavigationStartingEventArgs args)
    {
        if (_isAllowedFrameNavigation(args.Uri))
        {
            _log.Add(new SecurityEvent(SecurityEventKind.FrameNavigation, args.Uri, null, null, Decision.Allowed, "frame document created by the trusted page"));
            return;
        }

        if (AllowAllRequests)
        {
            _log.Add(new SecurityEvent(SecurityEventKind.FrameNavigation, args.Uri, null, null, Decision.PassedThrough, "host policy disabled by the test"));
            return;
        }

        args.Cancel = true;
        _log.Add(new SecurityEvent(SecurityEventKind.FrameNavigation, args.Uri, null, null, Decision.Denied, "frames never navigate away from their document"));
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        string uri = args.Request.Uri;
        string context = args.ResourceContext.ToString();
        string method = args.Request.Method;

        if (uri.StartsWith(_origin + "/", StringComparison.Ordinal))
        {
            ServeLocal(args, new Uri(uri), context, method);
            return;
        }

        if (method == "GET" && _allowedRemote.TryGetValue(uri, out string? messageId))
        {
            CoreWebView2Deferral deferral = args.GetDeferral();
            _ = ProxyRemoteAsync(args, deferral, uri, context, messageId);
            return;
        }

        if (AllowAllRequests)
        {
            _log.Add(new SecurityEvent(SecurityEventKind.Request, uri, context, method, Decision.PassedThrough, "request policy disabled by the test"));
            return;
        }

        Deny(args, uri, context, method, "not the application host and not allowed for this message");
    }

    private void ServeLocal(CoreWebView2WebResourceRequestedEventArgs args, Uri uri, string context, string method)
    {
        string path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (method != "GET")
        {
            Deny(args, uri.AbsoluteUri, context, method, "the application host only answers GET");
            return;
        }

        if (path.StartsWith(EmbeddedPathPrefix, StringComparison.Ordinal))
        {
            if (_embedded.TryGetValue(path[EmbeddedPathPrefix.Length..], out var resource))
            {
                Respond(args, 200, "OK", resource.Content, resource.ContentType);
                _log.Add(new SecurityEvent(SecurityEventKind.Request, uri.AbsoluteUri, context, method, Decision.ServedLocally, "embedded resource of a displayed message"));
                return;
            }

            Deny(args, uri.AbsoluteUri, context, method, "unknown or expired message token", 404);
            return;
        }

        string relative = path == "/" ? "index.html" : path.TrimStart('/');
        string file = Path.GetFullPath(Path.Combine(_assetDirectory, relative));
        if (!file.StartsWith(_assetDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            Deny(args, uri.AbsoluteUri, context, method, "no such application asset", 404);
            return;
        }

        byte[] content = File.ReadAllBytes(file);
        string contentType = ContentTypeOf(file);
        if (TransformDocument is not null && contentType.StartsWith("text/html", StringComparison.Ordinal))
        {
            content = System.Text.Encoding.UTF8.GetBytes(TransformDocument(System.Text.Encoding.UTF8.GetString(content)));
        }

        Respond(args, 200, "OK", content, contentType);
        _log.Add(new SecurityEvent(SecurityEventKind.Request, uri.AbsoluteUri, context, method, Decision.ServedLocally, "application asset"));
    }

    private async Task ProxyRemoteAsync(CoreWebView2WebResourceRequestedEventArgs args, CoreWebView2Deferral deferral, string uri, string context, string messageId)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
            using HttpResponseMessage response = await _remoteClient.SendAsync(request);
            string contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!response.IsSuccessStatusCode || !contentType.StartsWith("image/", StringComparison.Ordinal))
            {
                Deny(args, uri, context, "GET", $"remote response is not an image ({(int)response.StatusCode} {contentType})");
                return;
            }

            byte[] content = await response.Content.ReadAsByteArrayAsync();
            Respond(args, 200, "OK", content, contentType);
            _log.Add(new SecurityEvent(SecurityEventKind.Request, uri, context, "GET", Decision.ProxiedRemote, $"allowed by the host for message {messageId}"));
        }
        catch (HttpRequestException exception)
        {
            Deny(args, uri, context, "GET", $"remote fetch failed: {exception.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void Deny(CoreWebView2WebResourceRequestedEventArgs args, string uri, string context, string method, string reason, int status = 403)
    {
        args.Response = Environment.CreateWebResourceResponse(null, status, status == 404 ? "Not Found" : "Forbidden", "Cache-Control: no-store");
        _log.Add(new SecurityEvent(SecurityEventKind.Request, uri, context, method, Decision.Denied, reason));
    }

    private void Respond(CoreWebView2WebResourceRequestedEventArgs args, int status, string reason, byte[] content, string contentType)
    {
        string headers = $"Content-Type: {contentType}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer";
        args.Response = Environment.CreateWebResourceResponse(new MemoryStream(content), status, reason, headers);
    }

    private CoreWebView2Environment Environment => _environment ?? throw new InvalidOperationException("The policy is not attached to a WebView.");

    private static string ContentTypeOf(string file) => Path.GetExtension(file).ToUpperInvariant() switch
    {
        ".HTML" => "text/html; charset=utf-8",
        ".JS" => "text/javascript; charset=utf-8",
        ".CSS" => "text/css; charset=utf-8",
        ".SVG" => "image/svg+xml",
        ".PNG" => "image/png",
        _ => "application/octet-stream",
    };
}
