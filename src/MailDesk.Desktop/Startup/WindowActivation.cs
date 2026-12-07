using System.Windows;
using System.Windows.Interop;

namespace MailDesk.Desktop.Startup;

internal static class WindowActivation
{
    /// <summary>把視窗帶到使用者面前：隱藏時（例如以背景啟動或縮到系統匣）顯示、最小化時先還原，再設為前景視窗。</summary>
    public static void BringToFront(Window window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        NativeMethods.SetForegroundWindow(new WindowInteropHelper(window).Handle);
    }
}
