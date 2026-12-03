using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀主機的日誌訊息。只記錄種類與原因，不記錄網址、郵件內容或訊息的內容。</summary>
internal static partial class ReaderLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancelled a top-level navigation that the reader host did not start")]
    public static partial void TopLevelNavigationCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled a frame navigation that the user did not start")]
    public static partial void FrameNavigationCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a new window that the user did not request")]
    public static partial void NewWindowRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a download in the reader")]
    public static partial void DownloadRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Denied a permission request in the reader ({PermissionKind})")]
    public static partial void PermissionDenied(ILogger logger, CoreWebView2PermissionKind permissionKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused screen capture in the reader")]
    public static partial void ScreenCaptureRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused to launch an external protocol from the reader")]
    public static partial void ExternalProtocolRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused basic authentication in the reader")]
    public static partial void BasicAuthenticationRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a server certificate error in the reader")]
    public static partial void CertificateErrorRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Refused a request from the reader browser ({Refusal}, {Method}, {ResourceContext})")]
    public static partial void RequestRefused(ILogger logger, ReaderAssetRefusal refusal, string method, CoreWebView2WebResourceContext resourceContext);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected a message from the reader page ({Rejection})")]
    public static partial void MessageRejected(ILogger logger, ReaderMessageRejection rejection);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored a link that was not a user-initiated http, https or mailto link")]
    public static partial void LinkIgnored(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A link could not be handed over ({Outcome})")]
    public static partial void LinkNotHandedOver(ILogger logger, LinkOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The system browser could not be opened ({ExceptionType})")]
    public static partial void BrowserNotOpened(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The clipboard could not be written ({ExceptionType})")]
    public static partial void ClipboardNotWritten(ILogger logger, string exceptionType);
}
