using System.Text.Json;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Settings;

public sealed class PreferencesTests
{
    [Fact]
    public void Defaults_follow_the_system_with_standard_density_and_text_size()
    {
        var appearance = new AppearancePreferences();
        var language = new LanguagePreferences();

        Assert.Equal(ThemePreference.System, appearance.Theme);
        Assert.Equal(AccentColorSource.MailDeskBlue, appearance.AccentColor);
        Assert.Equal(Density.Standard, appearance.Density);
        Assert.Equal(TextSize.Standard, appearance.TextSize);
        Assert.Equal(InterfaceLanguage.System, language.Language);
    }

    [Fact]
    public void Text_size_has_five_levels_in_ascending_order()
    {
        Assert.Equal([TextSize.Small, TextSize.Standard, TextSize.Large, TextSize.ExtraLarge, TextSize.Largest], Enum.GetValues<TextSize>().Order());
    }

    [Fact]
    public void Preferences_are_serialized_with_enum_names_and_round_trip()
    {
        var appearance = new AppearancePreferences
        {
            Theme = ThemePreference.Dark,
            AccentColor = AccentColorSource.System,
            Density = Density.Compact,
            TextSize = TextSize.Small,
        };

        string json = JsonSerializer.Serialize(appearance);

        Assert.Equal("""{"Theme":"Dark","AccentColor":"System","Density":"Compact","TextSize":"Small"}""", json);
        Assert.Equal(appearance, JsonSerializer.Deserialize<AppearancePreferences>(json));
        Assert.Equal(
            new LanguagePreferences { Language = InterfaceLanguage.English },
            JsonSerializer.Deserialize<LanguagePreferences>(JsonSerializer.Serialize(new LanguagePreferences { Language = InterfaceLanguage.English })));
    }

    [Theory]
    [InlineData("\"Sepia\"")]
    [InlineData("2")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{ \"nested\": [1, 2] }")]
    [InlineData("[\"Dark\"]")]
    public void Unknown_value_falls_back_to_the_default_without_affecting_other_preferences(string themeValue)
    {
        string json = $$"""{"Theme":{{themeValue}},"Density":"compact","TextSize":"Largest"}""";

        AppearancePreferences appearance = JsonSerializer.Deserialize<AppearancePreferences>(json)!;

        Assert.Equal(ThemePreference.System, appearance.Theme);
        Assert.Equal(Density.Compact, appearance.Density);
        Assert.Equal(TextSize.Largest, appearance.TextSize);
    }

    [Theory]
    [InlineData(null, ThemePreference.Dark, AppThemeMode.Dark)]
    [InlineData(null, ThemePreference.Light, AppThemeMode.Light)]
    [InlineData(null, ThemePreference.System, AppThemeMode.System)]
    [InlineData(AppThemeMode.Light, ThemePreference.Dark, AppThemeMode.Light)]
    [InlineData(AppThemeMode.HighContrast, ThemePreference.Light, AppThemeMode.HighContrast)]
    public void Theme_argument_overrides_the_saved_preference_for_this_run(AppThemeMode? requested, ThemePreference saved, AppThemeMode expected)
    {
        Assert.Equal(expected, new AppearancePreferences { Theme = saved }.ResolveThemeMode(requested));
    }
}
