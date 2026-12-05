using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Compose;

/// <summary>撰寫介面的日誌訊息。只記錄例外，不記錄主旨、位址與內文。</summary>
internal static partial class ComposeShellLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "A compose view task failed")]
    public static partial void ComposeWorkFailed(ILogger logger, Exception exception);
}
