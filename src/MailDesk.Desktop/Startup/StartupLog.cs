using MailDesk.Presentation.Startup;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>啟動、結束與未處理例外的日誌訊息。訊息只含版本、路徑與代碼，不含任何郵件內容或帳號資訊。</summary>
internal static partial class StartupLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "MailDesk {Version} started; profile {ProfileRoot}; theme {Theme}; interface culture {Culture}")]
    public static partial void Started(ILogger logger, string version, string profileRoot, AppThemeMode theme, string culture);

    [LoggerMessage(Level = LogLevel.Information, Message = "MailDesk exiting with code {ExitCode}")]
    public static partial void Exiting(ILogger logger, int exitCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Another launch handed over {ArgumentCount} argument(s)")]
    public static partial void ActivatedByAnotherLaunch(ILogger logger, int argumentCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The arguments handed over by another launch were rejected ({Errors}); showing the main window instead")]
    public static partial void ForwardedArgumentsRejected(ILogger logger, string errors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A new message waiting for the first account was dropped; at most {Limit} can wait")]
    public static partial void PendingNewMessageDropped(ILogger logger, int limit);

    [LoggerMessage(Level = LogLevel.Error, Message = "A launch request could not be handled")]
    public static partial void LaunchRequestFailed(ILogger logger, Exception exception);


    [LoggerMessage(Level = LogLevel.Critical, Message = "The mail database could not be opened or migrated; startup stopped and the database was left untouched")]
    public static partial void MailDatabaseUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The storage writer did not finish its queued writes within {TimeoutSeconds} seconds of shutdown; exiting without waiting further")]
    public static partial void StorageReleaseTimedOut(ILogger logger, double timeoutSeconds);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception on the user interface thread; shutting down")]
    public static partial void UnhandledOnUserInterfaceThread(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception on a background thread; the process is terminating")]
    public static partial void UnhandledOnBackgroundThread(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A background task failed and its failure was never observed")]
    public static partial void UnobservedTaskFailure(ILogger logger, Exception exception);
}
