using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;
using DesignDensity = MailDesk.DesignSystem.Theming.Density;
using DesignTheme = MailDesk.DesignSystem.Theming.ThemePreference;
using PreferredDensity = MailDesk.Presentation.Settings.Density;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 把保存的外觀偏好與本次執行指定的外觀模式，轉成設計系統的外觀設定。
/// 偏好的型別屬於呈現層，設計系統不認得它，兩者只在這裡對應。
/// </summary>
internal static class Appearance
{
    /// <param name="preferences">保存的外觀偏好。</param>
    /// <param name="requestedTheme">命令列指定的外觀模式；有指定時只影響本次執行，不改變偏好。</param>
    public static AppearanceSettings ToSettings(AppearancePreferences preferences, AppThemeMode? requestedTheme) => new(
        preferences.ResolveThemeMode(requestedTheme) switch
        {
            AppThemeMode.Light => DesignTheme.Light,
            AppThemeMode.Dark => DesignTheme.Dark,
            AppThemeMode.HighContrast => DesignTheme.HighContrast,
            _ => DesignTheme.System,
        },
        preferences.AccentColor == AccentColorSource.System ? AccentSource.System : AccentSource.MailDeskBlue,
        preferences.Density == PreferredDensity.Compact ? DesignDensity.Compact : DesignDensity.Standard,
        preferences.TextSize switch
        {
            TextSize.Small => FontScale.Small,
            TextSize.Large => FontScale.Large,
            TextSize.ExtraLarge => FontScale.ExtraLarge,
            TextSize.Largest => FontScale.Largest,
            _ => FontScale.Standard,
        });
}
