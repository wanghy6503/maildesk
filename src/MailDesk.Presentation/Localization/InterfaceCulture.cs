using System.Globalization;
using MailDesk.Presentation.Settings;

namespace MailDesk.Presentation.Localization;

/// <summary>決定介面文字使用的文化。介面只有台灣繁體中文與英文兩種語言。</summary>
public static class InterfaceCulture
{
    public static CultureInfo TraditionalChinese { get; } = CultureInfo.GetCultureInfo("zh-TW");

    public static CultureInfo English { get; } = CultureInfo.GetCultureInfo("en");

    /// <summary>
    /// 依語言偏好決定介面文化。跟隨系統時，系統的介面語言是任何一種中文都使用台灣繁體中文，其餘一律使用英文。
    /// </summary>
    public static CultureInfo Resolve(InterfaceLanguage preference, CultureInfo systemUiCulture)
    {
        ArgumentNullException.ThrowIfNull(systemUiCulture);
        return preference switch
        {
            InterfaceLanguage.TraditionalChinese => TraditionalChinese,
            InterfaceLanguage.English => English,
            _ => systemUiCulture.TwoLetterISOLanguageName == "zh" ? TraditionalChinese : English,
        };
    }
}
