using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Shell;

/// <summary>
/// 外觀偏好的唯一入口：命令、設定飛出視窗與啟動流程都經由這裡讀寫，變更立即保存並通知外殼套用。
/// 啟動參數指定的外觀模式只影響本次執行，使用者自己選了主題之後就不再套用。
/// </summary>
public sealed class AppearanceController : ObservableObject
{
    private readonly ISettingsStore _settings;
    private AppearancePreferences _preferences;
    private AppThemeMode? _themeOverride;

    public AppearanceController(ISettingsStore settings, AppThemeMode? themeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _preferences = settings.Read(AppearancePreferences.SectionName, new AppearancePreferences());
        _themeOverride = themeOverride;
    }

    /// <summary>外觀改變之後引發，外殼據此套用主題。</summary>
    public event EventHandler? Changed;

    public AppearancePreferences Preferences => _preferences;

    /// <summary>本次執行指定的外觀模式；使用者選擇主題之後是 <see langword="null"/>。</summary>
    public AppThemeMode? ThemeOverride => _themeOverride;

    public ThemePreference Theme => _preferences.Theme;

    public AccentColorSource AccentColor => _preferences.AccentColor;

    public Density Density => _preferences.Density;

    public TextSize TextSize => _preferences.TextSize;

    /// <summary>目前字級對應的倍率。</summary>
    public double TextScale => LayoutAdaptation.TextScale(_preferences.TextSize);

    public void SetTheme(ThemePreference theme)
    {
        // 使用者明確選了主題，本次執行指定的外觀模式不再覆蓋它；
        // 偏好本身沒變也要通知，否則以參數啟動後選回同一個主題不會生效
        bool overrideCleared = _themeOverride is not null;
        _themeOverride = null;
        Update(_preferences with { Theme = theme }, overrideCleared);
    }

    public void SetAccentColor(AccentColorSource accent) => Update(_preferences with { AccentColor = accent });

    public void SetDensity(Density density) => Update(_preferences with { Density = density });

    public void SetTextSize(TextSize size) => Update(_preferences with { TextSize = Clamp(size) });

    public void IncreaseTextSize() => SetTextSize((TextSize)((int)_preferences.TextSize + 1));

    public void DecreaseTextSize() => SetTextSize((TextSize)((int)_preferences.TextSize - 1));

    public void ResetTextSize() => SetTextSize(TextSize.Standard);

    public void BindCommands(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.ThemeSystem, _ => SetTheme(ThemePreference.System));
        registry.Bind(CommandIds.ThemeLight, _ => SetTheme(ThemePreference.Light));
        registry.Bind(CommandIds.ThemeDark, _ => SetTheme(ThemePreference.Dark));
        registry.Bind(CommandIds.DensityStandard, _ => SetDensity(Density.Standard));
        registry.Bind(CommandIds.DensityCompact, _ => SetDensity(Density.Compact));
        registry.Bind(CommandIds.FontScaleIncrease, _ => IncreaseTextSize());
        registry.Bind(CommandIds.FontScaleDecrease, _ => DecreaseTextSize());
        registry.Bind(CommandIds.FontScaleReset, _ => ResetTextSize());
    }

    private static TextSize Clamp(TextSize size) =>
        (TextSize)Math.Clamp((int)size, (int)TextSize.Small, (int)TextSize.Largest);

    private void Update(AppearancePreferences next, bool force = false)
    {
        bool changed = next != _preferences;
        if (!changed && !force)
        {
            return;
        }

        if (changed)
        {
            _preferences = next;
            _settings.Write(AppearancePreferences.SectionName, next);
        }

        OnPropertyChanged(string.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
