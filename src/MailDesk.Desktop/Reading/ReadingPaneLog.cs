using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀窗格的日誌。只記錄型別與原因，不記錄位址、主旨、內文或網址。</summary>
internal static partial class ReadingPaneLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The reader's render process failed ({Kind}); the page is reloaded and the full state resent")]
    public static partial void RenderProcessFailed(ILogger logger, string kind);

    [LoggerMessage(Level = LogLevel.Error, Message = "A '{Type}' message was not sent because it does not match the reading page protocol: {Reason}")]
    public static partial void HostMessageInvalid(ILogger logger, string type, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A '{Type}' message from the reading page had unusable field values and was ignored")]
    public static partial void PageMessageInvalid(ILogger logger, string type);

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in a standalone reading window failed")]
    public static partial void StandaloneWorkFailed(ILogger logger, Exception exception);
}
