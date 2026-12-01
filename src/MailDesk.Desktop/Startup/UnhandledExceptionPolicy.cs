using System.Windows;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 未處理例外的統一處理：一律記錄；介面執行緒上的例外代表程式處於未知狀態，記錄後有秩序地結束而不是繼續執行。
/// </summary>
internal static class UnhandledExceptionPolicy
{
    public static void Attach(Application application, ILogger logger)
    {
        application.DispatcherUnhandledException += (_, e) =>
        {
            StartupLog.UnhandledOnUserInterfaceThread(logger, e.Exception);

            // 標為已處理，改由正常的關閉流程結束：背景服務得以停止，日誌得以寫完，結束代碼也明確
            e.Handled = true;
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
