using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;
using Wpf.Ui.Appearance;

namespace MailDesk.DesignSystem.Tests;

/// <summary>
/// 主題服務替換資源字典後，應用程式層級查到的值。系統若正處於對比主題，一律使用高對比，
/// 依淺色或深色設定的斷言在那種環境下沒有意義，因此略過。
/// </summary>
public sealed class ThemeServiceTests
{
    private static readonly AppearanceSettings Light = AppearanceSettings.Default with { Theme = ThemePreference.Light };

    [Theory]
    [InlineData(ThemePreference.Light, "#FFFFFF", "#2257D6")]
    [InlineData(ThemePreference.Dark, "#1A1F27", "#8BB5FF")]
    public void Theme_selects_the_matching_color_tokens_and_WPF_UI_theme(ThemePreference theme, string content, string accent)
    {
        (Color Content, Color Brush, Color Accent, ApplicationTheme WpfUi) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light with { Theme = theme });
            return (Resource<Color>("Md.Color.Surface.Content"), Resource<SolidColorBrush>("Md.Brush.Surface.Content").Color,
                Resource<Color>("Md.Color.Accent.Fill"), ApplicationThemeManager.GetAppTheme());
        });
        SkipInSystemHighContrast();

        Assert.Equal(ColorMath.Parse(content), actual.Content);
        Assert.Equal(ColorMath.Parse(content), actual.Brush);
        Assert.Equal(ColorMath.Parse(accent), actual.Accent);
        Assert.Equal(theme == ThemePreference.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, actual.WpfUi);
    }

    [Fact]
    public void Bridge_points_WPF_UI_accent_and_text_keys_to_MailDesk_tokens()
    {
        (Color Button, Color Check, Color Text, Color AccentColor) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light);
            return (Resource<SolidColorBrush>("AccentButtonBackground").Color, Resource<SolidColorBrush>("CheckBoxCheckBackgroundFillChecked").Color,
                Resource<SolidColorBrush>("TextFillColorPrimaryBrush").Color, Resource<Color>("SystemAccentColorPrimary"));
        });
        SkipInSystemHighContrast();

        Assert.Equal(ColorMath.Parse("#2257D6"), actual.Button);
        Assert.Equal(ColorMath.Parse("#2257D6"), actual.Check);
        Assert.Equal(ColorMath.Parse("#161D29"), actual.Text);
        Assert.Equal(ColorMath.Parse("#2257D6"), actual.AccentColor);
    }

    [Fact]
    public void High_contrast_tokens_use_the_current_system_colors()
    {
        (Color Text, Color Selected, Color Scrim, ThemeVariant Variant, ApplicationTheme WpfUi) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light with { Theme = ThemePreference.HighContrast });
            return (Resource<SolidColorBrush>("Md.Brush.Text.Primary").Color, Resource<Color>("Md.Color.Surface.Selected"),
                Resource<Color>("Md.Color.Surface.Scrim"), service.Variant, ApplicationThemeManager.GetAppTheme());
        });

        Assert.Equal(SystemColors.WindowTextColor, actual.Text);
        Assert.Equal(SystemColors.HighlightColor, actual.Selected);
        Assert.Equal(ColorMath.Parse("#99000000"), actual.Scrim);
        Assert.Equal(ThemeVariant.HighContrast, actual.Variant);
        Assert.Equal(ApplicationTheme.HighContrast, actual.WpfUi);
    }

    [Fact]
    public void Density_and_font_scale_change_the_metric_resources()
    {
        (double ControlHeight, double Subtitle, double SubtitleLine, double Space) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light with { Density = Density.Compact, FontScale = FontScale.Largest });
            return (Resource<double>("Md.Density.ControlHeight"), Resource<double>("Md.Font.Subtitle.Size"),
                Resource<double>("Md.Font.Subtitle.LineHeight"), Resource<double>("Md.Space.8"));
        });

        Assert.Equal(28, actual.ControlHeight);
        Assert.Equal(24, actual.Subtitle, 6);
        Assert.Equal(33, actual.SubtitleLine, 6);
        Assert.Equal(8, actual.Space);
    }

    [Fact]
    public void System_accent_is_adjusted_before_it_is_applied()
    {
        (Color Applied, Color Bridged, IReadOnlyDictionary<string, Color> Expected) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light with { Accent = AccentSource.System });
            return (Resource<Color>("Md.Color.Accent.Fill"), Resource<SolidColorBrush>("AccentButtonBackground").Color,
                AccentAdjuster.Adjust(ApplicationAccentColorManager.GetColorizationColor(), ThemeVariant.Light, Repository.Tokens));
        });
        SkipInSystemHighContrast();

        Assert.Equal(actual.Expected["Accent.Fill"], actual.Applied);
        Assert.Equal(actual.Expected["Accent.Fill"], actual.Bridged);
    }

    [Fact]
    public void Css_variables_carry_the_values_in_effect()
    {
        (string Css, IReadOnlyDictionary<string, string> Variables) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light with { Theme = ThemePreference.Dark, Density = Density.Compact, FontScale = FontScale.Large });
            return (service.ToCss(), service.CssVariables);
        });
        SkipInSystemHighContrast();

        Assert.Equal("#1A1F27", actual.Variables["--md-surface-content"]);
        Assert.Equal("rgb(255 255 255 / 0.071)", actual.Variables["--md-state-hover"]);
        Assert.Equal("28px", actual.Variables["--md-density-control-height"]);
        Assert.Equal("16.1px", actual.Variables["--md-font-body-size"]);
        Assert.StartsWith(":root {\n", actual.Css, StringComparison.Ordinal);
        Assert.Contains("  --md-font-body-line-height: 23px;\n", actual.Css, StringComparison.Ordinal);
    }

    [Fact]
    public void Elements_referencing_tokens_update_without_being_recreated()
    {
        (Color Light, Color Dark, double Standard, double Compact, Color Bridged) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light);
            var border = new System.Windows.Controls.Border();
            border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Md.Brush.Surface.Content");
            border.SetResourceReference(FrameworkElement.HeightProperty, "Md.Density.ControlHeight");
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "AccentButtonBackground");
            var window = new Window { Content = border };
            try
            {
                Color light = ((SolidColorBrush)border.Background).Color;
                double standard = border.Height;
                service.Apply(Light with { Theme = ThemePreference.Dark, Density = Density.Compact });
                return (light, ((SolidColorBrush)border.Background).Color, standard, border.Height, ((SolidColorBrush)border.BorderBrush).Color);
            }
            finally
            {
                window.Close();
            }
        });
        SkipInSystemHighContrast();

        Assert.Equal(ColorMath.Parse("#FFFFFF"), actual.Light);
        Assert.Equal(ColorMath.Parse("#1A1F27"), actual.Dark);
        Assert.Equal(32, actual.Standard);
        Assert.Equal(28, actual.Compact);
        Assert.Equal(ColorMath.Parse("#8BB5FF"), actual.Bridged);
    }

    [Fact]
    public void WPF_UI_theme_brushes_follow_the_theme_in_elements()
    {
        (Color Light, Color Dark, Color Found) actual = WpfThread.Invoke(service =>
        {
            service.Apply(Light);
            var border = new System.Windows.Controls.Border();
            border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "TextControlBackground");
            var window = new Window { Content = border };
            try
            {
                Color light = ((SolidColorBrush)border.Background).Color;
                service.Apply(Light with { Theme = ThemePreference.Dark });
                return (light, ((SolidColorBrush)border.Background).Color, Resource<SolidColorBrush>("TextControlBackground").Color);
            }
            finally
            {
                window.Close();
            }
        });
        SkipInSystemHighContrast();

        Assert.Equal(ColorMath.Parse("#B3FFFFFF"), actual.Light);
        Assert.Equal(actual.Found, actual.Dark);
        Assert.Equal(ColorMath.Parse("#0FFFFFFF"), actual.Dark);
    }

    [Fact]
    public void Changed_is_raised_after_every_apply()
    {
        int raised = WpfThread.Invoke(service =>
        {
            int count = 0;
            void Count(object? sender, EventArgs e) => count++;
            service.Changed += Count;
            service.Apply(Light);
            service.Apply(Light with { Density = Density.Compact });
            service.Changed -= Count;
            return count;
        });

        Assert.Equal(2, raised);
    }

    private static T Resource<T>(string key) => (T)Application.Current.FindResource(key);

    private static void SkipInSystemHighContrast() =>
        Assert.SkipWhen(SystemParameters.HighContrast, "The system is in a contrast theme, which always selects the high contrast tokens.");
}
