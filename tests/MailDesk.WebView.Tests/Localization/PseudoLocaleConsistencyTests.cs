using System.Globalization;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Localization;

namespace MailDesk.WebView.Tests.Localization;

/// <summary>
/// 設計系統自己實作假語系的轉換（它不參考其他專案）；這裡確認元件的文字與應用程式其他部分的轉換結果完全相同，
/// 假語系的截圖中才不會有沒經過轉換、看起來像寫死的元件文字。
/// </summary>
public sealed class PseudoLocaleConsistencyTests
{
    [Theory]
    [InlineData(nameof(MailStrings.NoSubject))]
    [InlineData(nameof(MailStrings.SearchClear))]
    [InlineData("AttachmentDownloading")]
    public void Design_system_text_in_the_pseudo_locale_is_the_same_transform_of_the_english_text(string key)
    {
        string english = InCulture(InterfaceCulture.English, () => MailStrings.Get(key));
        string pseudo = InCulture(PseudoLocalization.Culture, () => MailStrings.Get(key));

        Assert.Equal(PseudoLocalization.Transform(english), pseudo);
    }

    private static T InCulture<T>(CultureInfo culture, Func<T> action)
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
