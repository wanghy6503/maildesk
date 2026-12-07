using MailDesk.Presentation.Tray;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// <see cref="IApplicationShutdown"/> 的實作：關閉主視窗（撰寫中的草稿先依自動儲存保存、其他視窗一併關閉），
/// 主視窗關閉之後結束訊息迴圈，呼叫端的啟動流程接著停止背景工作並釋放儲存，結束代碼 0。
/// </summary>
/// <remarks>
/// 應用程式的關閉模式是「明確結束」：關閉主視窗本身不結束應用程式，縮到系統匣時主視窗只是隱藏。
/// 主視窗因為要保存草稿而取消這次關閉時，<see cref="IsExiting"/> 仍然是 <see langword="true"/>，保存完成後的再次關閉不會又縮到系統匣。
/// </remarks>
internal sealed partial class ApplicationShutdown(ILogger<ApplicationShutdown> logger) : IApplicationShutdown
{
    private bool _mainWindowClosed;

    /// <inheritdoc/>
    public bool IsExiting { get; private set; }

    /// <inheritdoc/>
    public void BeginExit()
    {
        if (IsExiting)
        {
            return;
        }

        IsExiting = true;
        LogExiting(logger);
        if (System.Windows.Application.Current is not { } application)
        {
            return;
        }

        if (application.MainWindow is { } window && !_mainWindowClosed)
        {
            window.Close();
            return;
        }

        application.Shutdown();
    }

    /// <summary>
    /// 主視窗真的關閉之後呼叫一次（縮到系統匣時不呼叫）：結束訊息迴圈。使用者按下關閉按鈕而設定是「結束」時，
    /// 結束流程也從這裡開始，不必先經過 <see cref="BeginExit"/>。
    /// </summary>
    public void OnMainWindowClosed()
    {
        if (_mainWindowClosed)
        {
            return;
        }

        _mainWindowClosed = true;
        IsExiting = true;
        System.Windows.Application.Current?.Shutdown();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exiting: closing every window and stopping the background work")]
    private static partial void LogExiting(ILogger logger);
}
