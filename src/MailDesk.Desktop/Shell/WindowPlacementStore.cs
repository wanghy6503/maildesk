using System.Windows;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Shell;

namespace MailDesk.Desktop.Shell;

/// <summary>視窗位置與大小的保存與還原。可見範圍的判斷在呈現層，這裡只提供目前的螢幕配置並套用結果。</summary>
internal static class WindowPlacementStore
{
    /// <summary>以設定中 <paramref name="section"/> 區段保存的位置還原視窗，調整到目前的螢幕配置下抓得到。</summary>
    public static void Restore(Window window, ISettingsStore settings, string section = WindowPlacement.SectionName)
    {
        WindowPlacement saved = settings.Read(section, new WindowPlacement());
        Apply(window, WindowPlacements.Restore(
            saved,
            ScreenWorkAreas.Current(),
            ScreenWorkAreas.PrimaryWorkArea(),
            window.MinWidth,
            window.MinHeight,
            LayoutTokens.Get("Md.Layout.TitleBarHeight")));
    }

    /// <summary>把視窗目前的位置寫到設定的 <paramref name="section"/> 區段。</summary>
    public static void Save(Window window, ISettingsStore settings, string section = WindowPlacement.SectionName)
    {
        if (Capture(window) is { } placement)
        {
            settings.Write(section, placement);
        }
    }

    /// <summary>把已經調整過的位置套到還沒顯示的視窗；<see langword="null"/> 時交給作業系統決定。</summary>
    public static void Apply(Window window, WindowPlacement? placement)
    {
        if (placement is not { HasBounds: true })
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

    /// <summary>視窗目前的位置；取不到時為 <see langword="null"/>。</summary>
    public static WindowPlacement? Capture(Window window)
    {
        // 最大化或最小化時保存還原後的大小，下次才不會以最大化的尺寸開在一般視窗
        Rect bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;
        if (bounds.IsEmpty)
        {
            return null;
        }

        return new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            IsMaximized = window.WindowState == WindowState.Maximized,
        };
    }
}
