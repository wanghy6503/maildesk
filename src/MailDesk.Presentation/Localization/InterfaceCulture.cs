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

    /// <summary>
    /// 格式化日期、時間與數字使用的文化：與介面文化一致（台灣繁體中文用台灣的慣例，英文用英文的慣例），
    /// 不跟隨 Windows 的地區格式，否則英文介面會出現中文的星期與月份。假語系的文字由英文轉換而來，格式也用英文。
    /// </summary>
    public static CultureInfo FormattingCulture(CultureInfo interfaceCulture)
    {
        ArgumentNullException.ThrowIfNull(interfaceCulture);
        return interfaceCulture.Equals(PseudoLocalization.Culture) ? PseudoLocalization.SourceCulture : interfaceCulture;
    }

    /// <summary>
    /// 讓目前的執行緒與之後建立的執行緒都以介面文化格式化：介面文化決定之後、建立任何介面物件之前呼叫一次。
    /// 程式碼中顯示用的格式化一律指定 <see cref="CultureInfo.CurrentCulture"/>，因此全部跟著介面文化。
    /// </summary>
    public static CultureInfo UseForFormatting(CultureInfo interfaceCulture)
    {
        CultureInfo culture = FormattingCulture(interfaceCulture);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
        return culture;
    }
}
