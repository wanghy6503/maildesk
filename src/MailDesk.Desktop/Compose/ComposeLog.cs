using MailDesk.Presentation.Compose.Editor;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Compose;

/// <summary>編輯器主機的日誌訊息。只記錄種類與原因，不記錄網址、郵件內容、位址或訊息的內容。</summary>
internal static partial class ComposeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancelled a top-level navigation that the compose editor host did not start")]
    public static partial void TopLevelNavigationCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled a frame navigation in the compose editor")]
    public static partial void FrameNavigationCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a new window in the compose editor")]
    public static partial void NewWindowRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a download in the compose editor")]
    public static partial void DownloadRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Denied a permission request in the compose editor ({PermissionKind})")]
    public static partial void PermissionDenied(ILogger logger, CoreWebView2PermissionKind permissionKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused screen capture in the compose editor")]
    public static partial void ScreenCaptureRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused to launch an external protocol from the compose editor")]
    public static partial void ExternalProtocolRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused basic authentication in the compose editor")]
    public static partial void BasicAuthenticationRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a server certificate error in the compose editor")]
    public static partial void CertificateErrorRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Refused a request from the compose editor browser ({Refusal}, {Method}, {ResourceContext})")]
    public static partial void RequestRefused(ILogger logger, ComposeRefusal refusal, string method, CoreWebView2WebResourceContext resourceContext);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored a message that did not come from the compose editor page")]
    public static partial void UntrustedMessageIgnored(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Compose editor protocol: {Kind} ({MessageType}, {Detail})")]
    public static partial void ProtocolProblem(ILogger logger, ComposeEditorDiagnosticKind kind, string? messageType, string? detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A compose editor browser process failed ({Kind})")]
    public static partial void ProcessFailed(ILogger logger, CoreWebView2ProcessFailedKind kind);
}
