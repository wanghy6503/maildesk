using MailDesk.Core.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Diagnostics;

/// <summary>
/// 以 WebView2 的 API 讀取安裝的執行階段版本（不建立瀏覽器程序），與 MailDesk 支援的最低版本比較。
/// </summary>
internal sealed class WebView2RuntimeProbe : IBrowserRuntimeProbe
{
    /// <summary>
    /// 支援的最低執行階段版本：應用程式以 WebView2 SDK 1.0.4370 建置，對應組建編號 4370 的執行階段（158 版），
    /// 閱讀區與撰寫區的行為只在這個版本驗證過；較舊的執行階段未經驗證，所以健康檢查提出警告。升級 SDK 時一併提高這個值。
    /// </summary>
    public const string MinimumRuntimeVersion = "158.0.4370.0";

    public BrowserRuntimeInfo Probe()
    {
        string? version;
        try
        {
            version = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            version = null;
        }

        return string.IsNullOrEmpty(version)
            ? new BrowserRuntimeInfo(null, MinimumRuntimeVersion, IsSupported: false)
            : new BrowserRuntimeInfo(version, MinimumRuntimeVersion, CoreWebView2Environment.CompareBrowserVersions(version, MinimumRuntimeVersion) >= 0);
    }
}
