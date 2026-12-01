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

    public static void ShowUnhandledError(string logsDirectory) =>
        MessageBox.Show(StartupText.UnhandledErrorMessage(logsDirectory), StartupText.UnhandledErrorTitle, MessageBoxButton.OK, MessageBoxImage.Error);
}
