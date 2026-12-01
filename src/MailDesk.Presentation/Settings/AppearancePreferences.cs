using System.Text.Json.Serialization;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Settings;

/// <summary>
/// 外觀偏好，保存在設定的 <see cref="SectionName"/> 區段。每個列舉的預設成員（數值 0）就是預設值，
/// 設定檔中缺少或無法辨識的項目都退回它。
/// </summary>
public sealed record AppearancePreferences
{
    public const string SectionName = "appearance";

    public ThemePreference Theme { get; init; }

    public AccentColorSource AccentColor { get; init; }

    public Density Density { get; init; }

    public TextSize TextSize { get; init; }

    /// <summary>本次執行的外觀模式：命令列有指定時以它為準且不改變偏好，否則依保存的主題偏好。</summary>
    public AppThemeMode ResolveThemeMode(AppThemeMode? requested) => requested ?? Theme switch
    {
        ThemePreference.Light => AppThemeMode.Light,
        ThemePreference.Dark => AppThemeMode.Dark,
        _ => AppThemeMode.System,
    };
}

[JsonConverter(typeof(PreferenceEnumConverter<ThemePreference>))]
public enum ThemePreference
{
    /// <summary>跟隨作業系統的淺色或深色設定。</summary>
    System,
    Light,
    Dark,
}

[JsonConverter(typeof(PreferenceEnumConverter<AccentColorSource>))]
public enum AccentColorSource
{
    /// <summary>MailDesk 自己的藍色。</summary>
    MailDeskBlue,

    /// <summary>作業系統目前的強調色。</summary>
    System,
}

[JsonConverter(typeof(PreferenceEnumConverter<Density>))]
public enum Density
{
    Standard,
    Compact,
}

/// <summary>介面文字的字級，由小到大排列；標準字級的數值是 0，因此也是預設值。</summary>
[JsonConverter(typeof(PreferenceEnumConverter<TextSize>))]
public enum TextSize
{
    Small = -1,
    Standard = 0,
    Large = 1,
    ExtraLarge = 2,
    Largest = 3,
}
