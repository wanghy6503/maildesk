namespace MailDesk.DesignSystem.Theming;

/// <summary>使用者選擇的主題。系統啟用對比主題時，不論選擇為何都使用高對比。</summary>
public enum ThemePreference
{
    System,
    Light,
    Dark,
    HighContrast,
}

/// <summary>實際生效的主題，決定使用哪一份色彩 tokens。</summary>
public enum ThemeVariant
{
    Light,
    Dark,
    HighContrast,
}

public enum AccentSource
{
    /// <summary>來源檔定義的 MailDesk 藍，對比已事先計算。</summary>
    MailDeskBlue,

    /// <summary>Windows 的強調色，套用前調整到符合對比要求。</summary>
    System,
}

/// <summary>名稱與來源檔中密度的名稱相同。</summary>
public enum Density
{
    Standard,
    Compact,
}

/// <summary>名稱與來源檔中字級倍率的名稱相同。</summary>
public enum FontScale
{
    Small,
    Standard,
    Large,
    ExtraLarge,
    Largest,
}

/// <summary>外觀設定。主題服務依它與系統目前的狀態決定所有 token 的實際值。</summary>
public sealed record AppearanceSettings(ThemePreference Theme, AccentSource Accent, Density Density, FontScale FontScale)
{
    public static AppearanceSettings Default { get; } = new(ThemePreference.System, AccentSource.MailDeskBlue, Density.Standard, FontScale.Standard);
}
