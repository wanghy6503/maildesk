using System.Runtime.InteropServices;
using System.Windows;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Windows;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 目前連接的每一台螢幕扣掉工作列之後的區域，換算成視窗位置使用的單位。
/// </summary>
/// <remarks>
/// 系統以實體像素回報螢幕配置，視窗的位置與大小則是與螢幕縮放無關的單位。兩者的比例不另外假設，
/// 而是由虛擬桌面在兩種單位下的寬度相除得到，與視窗位置使用的換算一致。
/// </remarks>
internal static partial class ScreenWorkAreas
{
    private const int VirtualScreenWidthMetric = 78;
    private const uint PrimaryMonitorFlag = 1;
    private const int EffectiveDpi = 0;
    private const double DefaultDpi = 96;

    public static IReadOnlyList<ScreenArea> Current()
    {
        double scale = PixelsToWindowUnits();
        List<ScreenArea> areas = [];
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                areas.Add(new ScreenArea(
                    info.Work.Left * scale,
                    info.Work.Top * scale,
                    (info.Work.Right - info.Work.Left) * scale,
                    (info.Work.Bottom - info.Work.Top) * scale));
            }

            return true;
        }, 0);

        // 沒有列舉到任何螢幕時退回主要螢幕的工作區，還原的位置仍然有可以比對的範圍
        return areas.Count > 0 ? areas : [PrimaryWorkArea()];
    }

    /// <summary>
    /// 目前的螢幕配置，以實體像素表示，每台螢幕帶著自己的縮放比例。保存位置的換算比例是系統的縮放比例：
    /// 與 <see cref="Current"/> 換算視窗位置的比例相同，所以既有的保存值換算回來是同一個位置。
    /// </summary>
    public static DisplayLayout Layout()
    {
        double positionScale = 1 / PixelsToWindowUnits();
        List<DisplayScreen> screens = [];
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                // 取不到螢幕的 DPI 時以系統的縮放比例代替
                double scale = GetDpiForMonitor(monitor, EffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0 ? dpiX / DefaultDpi : positionScale;
                screens.Add(new DisplayScreen(ToPixels(info.Monitor), ToPixels(info.Work), scale, (info.Flags & PrimaryMonitorFlag) != 0));
            }

            return true;
        }, 0);

        if (screens.Count == 0)
        {
            // 沒有列舉到任何螢幕時退回主要螢幕的工作區，還原的位置仍然有可以比對的範圍
            ScreenArea work = PrimaryWorkArea();
            var area = new PixelRect(work.Left * positionScale, work.Top * positionScale, work.Width * positionScale, work.Height * positionScale);
            screens.Add(new DisplayScreen(area, area, positionScale, IsPrimary: true));
        }

        return new DisplayLayout(screens, positionScale);
    }

    public static ScreenArea PrimaryWorkArea()
    {
        Rect work = SystemParameters.WorkArea;
        return new ScreenArea(work.Left, work.Top, work.Width, work.Height);
    }

    private static double PixelsToWindowUnits()
    {
        int pixels = GetSystemMetrics(VirtualScreenWidthMetric);
        return pixels > 0 ? SystemParameters.VirtualScreenWidth / pixels : 1.0;
    }

    private static PixelRect ToPixels(Rectangle rectangle) =>
        new(rectangle.Left, rectangle.Top, rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rectangle Monitor;
        public Rectangle Work;
        public uint Flags;
    }

    private delegate bool MonitorCallback(nint monitor, nint deviceContext, nint clip, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint deviceContext, nint clip, MonitorCallback callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
