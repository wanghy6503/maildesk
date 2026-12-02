using System.Windows;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Shell;

namespace MailDesk.Desktop.Shell;

/// <summary>視窗位置與大小的保存與還原。可見範圍的判斷在呈現層，這裡只提供目前的螢幕配置並套用結果。</summary>
internal static class WindowPlacementStore
{
    public static void Restore(Window window, ISettingsStore settings)
    {
        WindowPlacement saved = settings.Read(WindowPlacement.SectionName, new WindowPlacement());
        WindowPlacement? placement = WindowPlacements.Restore(
            saved,
            ScreenWorkAreas.Current(),
            ScreenWorkAreas.PrimaryWorkArea(),
            window.MinWidth,
            window.MinHeight,
            LayoutTokens.Get("Md.Layout.TitleBarHeight"));

        if (placement is null)
        {
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = placement.Left!.Value;
        window.Top = placement.Top!.Value;
        window.Width = placement.Width!.Value;
        window.Height = placement.Height!.Value;
        window.WindowState = placement.IsMaximized ? WindowState.Maximized : WindowState.Normal;
    }

    public static void Save(Window window, ISettingsStore settings)
    {
        // 最大化或最小化時保存還原後的大小，下次才不會以最大化的尺寸開在一般視窗
        Rect bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        settings.Write(WindowPlacement.SectionName, new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            IsMaximized = window.WindowState == WindowState.Maximized,
        });
    }

}
