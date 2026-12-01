using System.Globalization;
using System.Resources;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Localization;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData(InterfaceLanguage.System, "zh-TW", "zh-TW")]
    [InlineData(InterfaceLanguage.System, "zh-CN", "zh-TW")]
    [InlineData(InterfaceLanguage.System, "zh-HK", "zh-TW")]
    [InlineData(InterfaceLanguage.System, "en-US", "en")]
    [InlineData(InterfaceLanguage.System, "ja-JP", "en")]
    [InlineData(InterfaceLanguage.System, "fr-FR", "en")]
    [InlineData(InterfaceLanguage.TraditionalChinese, "en-US", "zh-TW")]
    [InlineData(InterfaceLanguage.English, "zh-TW", "en")]
    public void Interface_culture_follows_the_preference_and_otherwise_the_system_language(InterfaceLanguage preference, string system, string expected)
    {
        CultureInfo culture = InterfaceCulture.Resolve(preference, CultureInfo.GetCultureInfo(system));

        Assert.Equal(expected, culture.Name);
    }

    [Fact]
    public void Text_comes_from_the_resource_file_of_the_interface_culture()
    {
        string english = InCulture(InterfaceCulture.English, () => StartupText.StartupRejectedTitle);
        string chinese = InCulture(InterfaceCulture.TraditionalChinese, () => StartupText.StartupRejectedTitle);

        Assert.Equal("MailDesk couldn't start", english);
        Assert.NotEqual(english, chinese);
        Assert.StartsWith("MailDesk ", chinese, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_key_is_an_error_rather_than_visible_text()
    {
        StringTable table = StringTable.For<StartupText>();

        Assert.Throws<MissingManifestResourceException>(() => InCulture(InterfaceCulture.English, () => table["NoSuchKey"]));
    }

    [Fact]
    public void Pseudo_localization_marks_accents_and_lengthens_the_text()
    {
        const string Source = "Unrecognized argument";

        string pseudo = PseudoLocalization.Transform(Source);

        Assert.StartsWith("[", pseudo, StringComparison.Ordinal);
        Assert.EndsWith("]", pseudo, StringComparison.Ordinal);
        Assert.Contains("Ünrécögnízéd árgümént", pseudo, StringComparison.Ordinal);
        Assert.True(pseudo.Length >= Source.Length * 1.3, $"'{pseudo}' is not at least 30% longer than '{Source}'.");
    }

    [Fact]
    public void Pseudo_localization_keeps_placeholders_usable_for_formatting()
    {
        string pseudo = PseudoLocalization.Transform("Move {0} of {1:N0} items {{literal}}");

        Assert.Contains("{0}", pseudo, StringComparison.Ordinal);
        Assert.Contains("{1:N0}", pseudo, StringComparison.Ordinal);
        Assert.Contains("{{lítérál}}", pseudo, StringComparison.Ordinal);

        string formatted = string.Format(CultureInfo.InvariantCulture, pseudo, "a", 1234);
        Assert.StartsWith("[Mövé a öf 1,234 ítéms {lítérál} ", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void String_table_returns_pseudo_text_based_on_english_under_the_pseudo_culture()
    {
        string english = InCulture(InterfaceCulture.English, () => StartupText.UnknownArgument("--bogus"));
        string pseudo = InCulture(PseudoLocalization.Culture, () => StartupText.UnknownArgument("--bogus"));

        Assert.Equal("Unrecognized argument: --bogus", english);
        Assert.StartsWith("[Ünrécögnízéd árgümént: --bogus ", pseudo, StringComparison.Ordinal);
        Assert.EndsWith("]", pseudo, StringComparison.Ordinal);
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
