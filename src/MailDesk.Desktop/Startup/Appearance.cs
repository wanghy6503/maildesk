using System.Windows;
using MailDesk.Presentation.Startup;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 套用外觀模式。跟隨系統時，之後系統切換淺色或深色，視窗也跟著切換。
/// 這裡沒有高對比的色彩資源，高對比模式暫時與跟隨系統的處理相同。
/// </summary>
internal static class Appearance
{
    public static void Apply(Window window, AppThemeMode mode)
    {
        switch (mode)
        {
            case AppThemeMode.Light:
                ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, updateAccent: true);
                break;
            case AppThemeMode.Dark:
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, updateAccent: true);
                break;
            default:
                bool systemIsDark = ApplicationThemeManager.GetSystemTheme()
                    is SystemTheme.Dark or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2 or SystemTheme.Glow or SystemTheme.CapturedMotion;
                ApplicationThemeManager.Apply(systemIsDark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Mica, updateAccent: true);
                SystemThemeWatcher.Watch(window);
                break;
        }
    }
}
