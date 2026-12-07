using System.Text.Json.Serialization;
using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Settings;

/// <summary>語言偏好，保存在設定的 <see cref="SectionName"/> 區段。介面文化在啟動時決定，變更在下次啟動時生效。</summary>
public sealed record LanguagePreferences
{
    public const string SectionName = "language";

    public InterfaceLanguage Language { get; init; }

    /// <summary>讀取語言偏好；區段不存在或無法還原時是跟隨系統。</summary>
    public static LanguagePreferences Read(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Read(SectionName, new LanguagePreferences()) ?? new LanguagePreferences();
    }
}

[JsonConverter(typeof(PreferenceEnumConverter<InterfaceLanguage>))]
public enum InterfaceLanguage
{
    /// <summary>系統的介面語言是中文時使用台灣繁體中文，否則使用英文。</summary>
    System,
    TraditionalChinese,
    English,
}

/// <summary>
/// 介面語言偏好的擁有者：設定中心經由它讀寫，並以它判斷是否需要重新啟動。介面文化只在啟動時決定，
/// 所以保存之後要到下次啟動才生效；<see cref="StartupLanguage"/> 是這次執行生效的偏好。
/// </summary>
/// <remarks>
/// 整個程序一個實例。建立時讀取的值就是這次執行生效的偏好：在這之前沒有其他寫入者（啟動時只讀取）。
/// </remarks>
public sealed class LanguageSettings
{
    private readonly ISettingsStore _settings;

    public LanguageSettings(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        StartupLanguage = LanguagePreferences.Read(settings).Language;
    }

    /// <summary>語言偏好改變並保存之後引發。</summary>
    public event EventHandler? Changed;

    /// <summary>這次執行生效的語言偏好。</summary>
    public InterfaceLanguage StartupLanguage { get; }

    /// <summary>保存的語言偏好（下次啟動時生效）。</summary>
    public InterfaceLanguage Current => LanguagePreferences.Read(_settings).Language;

    /// <summary>保存的偏好與這次執行生效的不同：要重新啟動才會套用。</summary>
    public bool RestartRequired => Current != StartupLanguage;

    /// <summary>保存語言偏好；與目前保存的相同時不寫入也不通知。</summary>
    public void Set(InterfaceLanguage language)
    {
        LanguagePreferences current = LanguagePreferences.Read(_settings);
        if (current.Language == language)
        {
            return;
        }

        _settings.Write(LanguagePreferences.SectionName, current with { Language = language });
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
