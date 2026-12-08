using System.Windows;
using MailDesk.Presentation.Startup;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 啟動失敗與必須關閉時告知使用者的訊息視窗。這時主題與應用程式資源可能還沒有載入，或已處於未知狀態，
/// 因此使用系統原生的訊息視窗。由自動化流程執行時不顯示，以免沒有人回應的視窗讓流程卡住。
/// </summary>
internal static class StartupDialogs
{
    public static void ShowStartupRejected(IReadOnlyList<string> errors) =>
        MessageBox.Show(StartupText.StartupRejectedMessage(errors), StartupText.StartupRejectedTitle, MessageBoxButton.OK, MessageBoxImage.Error);

    /// <summary>郵件資料庫無法開啟或移轉，應用程式不啟動。</summary>
    /// <param name="newerVersion">資料庫由較新版本的應用程式寫入過。</param>
    /// <param name="logsDirectory">記錄詳細原因的日誌資料夾。</param>
    public static void ShowMailDatabaseUnavailable(bool newerVersion, string logsDirectory) =>
        MessageBox.Show(
            newerVersion ? StartupText.MailDatabaseNewerMessage(logsDirectory) : StartupText.MailDatabaseUnavailableMessage(logsDirectory),
            StartupText.StartupRejectedTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    /// <summary>
    /// 前置檢查沒有通過，應用程式不啟動。缺少瀏覽器元件時一併提供官方下載頁的網址，
    /// 使用者可以直接複製；這時還不能開啟瀏覽器，因為缺的正是它。
    /// </summary>
    /// <param name="failure">沒有通過的項目。</param>
    /// <param name="profileRoot">設定檔目錄；設定檔位置有問題時說明中要指出是哪一個。</param>
    public static void ShowStartupCheckFailed(Installation.StartupCheckFailure failure, string profileRoot) =>
        MessageBox.Show(
            failure switch
            {
                Installation.StartupCheckFailure.BrowserRuntimeMissing =>
                    StartupText.BrowserRuntimeMissingMessage(Installation.StartupChecks.BrowserRuntimeDownloadUri),
                Installation.StartupCheckFailure.DatabaseEngineUnavailable => StartupText.DatabaseEngineUnavailableMessage,
                _ => StartupText.ProfileInsideInstallRootMessage(profileRoot),
            },
            StartupText.StartupRejectedTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    public static void ShowUnhandledError(string logsDirectory) =>
        MessageBox.Show(StartupText.UnhandledErrorMessage(logsDirectory), StartupText.UnhandledErrorTitle, MessageBoxButton.OK, MessageBoxImage.Error);
}
