using MailDesk.Core.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Diagnostics;

/// <summary>
/// 以 WebView2 的 API 讀取安裝的執行階段版本（不建立瀏覽器程序），與 MailDesk 支援的最低版本比較。
/// </summary>
internal sealed class WebView2RuntimeProbe : IBrowserRuntimeProbe
{
    /// <summary>
    /// 支援的最低執行階段版本。應用程式以 WebView2 SDK 1.0.4370 建置，SDK 中的 API 需要組建編號至少 4370 的執行階段
    /// （158 版）；較舊的執行階段缺少閱讀區與撰寫區使用的 API，而且閱讀頁的行為只在這個版本以上驗證過。
    /// 升級 SDK 時一併提高這個值。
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
