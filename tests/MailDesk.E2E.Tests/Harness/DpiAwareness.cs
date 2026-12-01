namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 讓測試行程以每個螢幕各自的 DPI 運作。
/// 測試主機可能由 dotnet 啟動而套用不到本專案的資訊清單，因此在執行期設定。
/// 若行程不是 DPI 感知，系統會把座標與視窗大小換算成 96 DPI 的虛擬值，
/// 在 175% 縮放下截圖會被裁切、尺寸也會對不上。
/// </summary>
internal static class DpiAwareness
{
    private static readonly Lazy<bool> Enabled = new(Enable);

    public static void Ensure() => _ = Enabled.Value;

    private static bool Enable()
    {
        // 行程已經設定過感知模式時會失敗，這不影響結果；以下以實際生效的模式為準
        NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);

        int awareness = NativeMethods.GetAwarenessFromDpiAwarenessContext(NativeMethods.GetThreadDpiAwarenessContext());
        if (awareness != NativeMethods.ProcessPerMonitorDpiAware)
        {
            throw new InvalidOperationException(
                $"The test process must be per-monitor DPI aware for screen coordinates to be physical pixels, but its awareness is {awareness}.");
        }

        return true;
    }
}
