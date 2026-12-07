using System.Runtime.InteropServices;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// UI Automation 沒有涵蓋的少數 Win32 呼叫：DPI 感知、視窗實際可見範圍、視窗自行繪製與模擬使用者關閉視窗。
/// </summary>
internal static partial class NativeMethods
{
    internal const nint DpiAwarenessContextPerMonitorAwareV2 = -4;
    internal const int ProcessPerMonitorDpiAware = 2;

    internal const int DwmwaExtendedFrameBounds = 9;

    // 透過 DWM 取得視窗完整合成後的內容；沒有這個旗標時，WPF 這類以 DirectX 繪製的視窗會得到空白畫面
    internal const uint PwRenderFullContent = 0x2;

    internal const uint WmSysCommand = 0x0112;
    internal const nint ScClose = 0xF060;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll")]
    internal static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    internal static partial int GetAwarenessFromDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PrintWindow(nint hwnd, nint hdc, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
