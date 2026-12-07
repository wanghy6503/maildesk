using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using MailDesk.Core.Diagnostics;

namespace MailDesk.Desktop.Diagnostics;

/// <summary>
/// 診斷匯出的環境資訊：作業系統與 .NET 的描述、WebView2 執行階段與 MailDesk 的版本、每個螢幕的 DPI 與介面語言。
/// 不包含使用者名稱、電腦名稱或任何路徑。
/// </summary>
internal sealed partial class WindowsDiagnosticsEnvironment(IBrowserRuntimeProbe browser) : IDiagnosticsEnvironmentSource
{
    /// <summary><c>MDT_EFFECTIVE_DPI</c>：考慮使用者縮放設定之後的 DPI。</summary>
    private const int EffectiveDpi = 0;

    public DiagnosticsEnvironment Capture()
    {
        string application = typeof(WindowsDiagnosticsEnvironment).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        string? browserVersion = null;
        try
        {
            browserVersion = browser.Probe().Version;
        }
#pragma warning disable CA1031 // 環境資訊的任何一項取不到都不影響匯出：瀏覽器元件記為沒有
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        return new DiagnosticsEnvironment(
            RuntimeInformation.OSDescription,
            RuntimeInformation.FrameworkDescription,
            browserVersion,
            application,
            Screens(),
            CultureInfo.CurrentUICulture.Name);
    }

    private static List<DiagnosticsScreen> Screens()
    {
        List<DiagnosticsScreen> screens = [];
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            screens.Add(GetDpiForMonitor(monitor, EffectiveDpi, out uint x, out uint y) == 0
                ? new DiagnosticsScreen((int)x, (int)y)
                : new DiagnosticsScreen(0, 0));
            return true;
        }, 0);
        return screens;
    }

    private delegate bool MonitorCallback(nint monitor, nint deviceContext, nint clip, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint deviceContext, nint clip, MonitorCallback callback, nint data);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
