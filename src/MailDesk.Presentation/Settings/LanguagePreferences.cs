using System.Text.Json.Serialization;

namespace MailDesk.Presentation.Settings;

/// <summary>語言偏好，保存在設定的 <see cref="SectionName"/> 區段。介面文化在啟動時決定，變更在下次啟動時生效。</summary>
public sealed record LanguagePreferences
{
    public const string SectionName = "language";

    public InterfaceLanguage Language { get; init; }
}

[JsonConverter(typeof(PreferenceEnumConverter<InterfaceLanguage>))]
public enum InterfaceLanguage
{
    /// <summary>系統的介面語言是中文時使用台灣繁體中文，否則使用英文。</summary>
    System,
    TraditionalChinese,
    English,
}
