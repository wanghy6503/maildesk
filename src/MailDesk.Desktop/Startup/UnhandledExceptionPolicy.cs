using System.Windows;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 未處理例外的統一處理：一律記錄；介面執行緒上的例外代表程式處於未知狀態，記錄後有秩序地結束而不是繼續執行。
/// </summary>
internal static class UnhandledExceptionPolicy
{
    /// <param name="application">要監看的應用程式。</param>
    /// <param name="logger">記錄例外的日誌。</param>
    /// <param name="logsDirectory">日誌所在的資料夾，告知使用者到哪裡取得錯誤的詳細資訊。</param>
    /// <param name="unattended">由自動化流程執行時不顯示訊息視窗，只以結束代碼與日誌表達。</param>
    public static void Attach(Application application, ILogger logger, string logsDirectory, bool unattended)
    {
        bool shuttingDown = false;
        application.DispatcherUnhandledException += (_, e) =>
        {
            // 標為已處理，改由正常的關閉流程結束：背景服務得以停止，日誌得以寫完，結束代碼也明確
            e.Handled = true;

            // 訊息視窗開著時訊息迴圈仍在運作，期間再發生的例外只記錄，不再疊出第二個視窗
            StartupLog.UnhandledOnUserInterfaceThread(logger, e.Exception);
            if (shuttingDown)
            {
                return;
            }

            shuttingDown = true;
            if (!unattended)
            {
                StartupDialogs.ShowUnhandledError(logsDirectory);
            }

            application.Shutdown(ExitCodes.UnhandledError);
        };

        // 背景執行緒上的未處理例外無法攔下，行程一定會結束；這裡只確保留下紀錄
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            StartupLog.UnhandledOnBackgroundThread(logger, e.ExceptionObject as Exception);

        // 沒有人等待的工作失敗不影響程式狀態，記錄後繼續執行
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            StartupLog.UnobservedTaskFailure(logger, e.Exception);
            e.SetObserved();
        };
    }
}
