using MailDesk.Presentation.Commands;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Shell;

/// <summary>外殼的日誌訊息。只含命令識別字、快捷鍵與錯誤，不含任何郵件內容或帳號資訊。</summary>
internal static partial class ShellLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "These commands have no executor: {CommandIds}")]
    public static partial void IncompleteCommands(ILogger logger, string commandIds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored the custom shortcut '{Shortcut}' for '{CommandId}': {Reason}")]
    public static partial void IgnoredShortcut(ILogger logger, string? shortcut, string commandId, IgnoredBindingReason reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Loading mail failed")]
    public static partial void LoadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Retrying the load failed")]
    public static partial void RetryFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A mail action or its undo failed")]
    public static partial void OperationFailed(ILogger logger, Exception exception);
}
