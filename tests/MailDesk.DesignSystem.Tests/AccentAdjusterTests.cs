using System.Windows.Media;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

public sealed class AccentAdjusterTests
{
    /// <summary>
    /// 每 30 度一個色相，搭配三種飽和度與五種明度，再加上純黑、純白與三種灰色，代表使用者可能選擇的任何 Windows 強調色。
    /// </summary>
    private static readonly Color[] Inputs =
    [
        .. from hue in Enumerable.Range(0, 12).Select(step => step * 30.0)
           from saturation in new[] { 0.35, 0.7, 1.0 }
           from lightness in new[] { 0.15, 0.3, 0.5, 0.7, 0.85 }
           select ColorMath.FromHsl(hue, saturation, lightness),
        Colors.Black, Colors.White, ColorMath.Parse("#404040"), ColorMath.Parse("#808080"), ColorMath.Parse("#C0C0C0"),
        ColorMath.Parse("#0078D4"),
    ];

    public static TheoryData<string, ThemeVariant> SystemAccents =>
    [
        .. Inputs.SelectMany(color => new[]
        {
            (ColorMath.ToXaml(color), ThemeVariant.Light),
            (ColorMath.ToXaml(color), ThemeVariant.Dark),
        }),
    ];

    /// <summary>有色相可言的輸入；灰階沒有色相，不檢查色相是否保留。</summary>
    public static TheoryData<string, ThemeVariant> ChromaticAccents =>
    [
        .. Inputs.Where(color => ColorMath.ToHsl(color).Saturation > 0).SelectMany(color => new[]
        {
            (ColorMath.ToXaml(color), ThemeVariant.Light),
            (ColorMath.ToXaml(color), ThemeVariant.Dark),
        }),
    ];

    [Theory]
    [MemberData(nameof(SystemAccents))]
    public void Adjusted_system_accent_passes_every_contrast_pair(string systemAccent, ThemeVariant variant)
    {
        Dictionary<string, Color> colors = Adjusted(systemAccent, variant);

        IReadOnlyList<ContrastResult> results = ContrastEvaluator.Evaluate(Repository.Tokens, colors);

        Assert.Equal(159, results.Count);
        Assert.Empty(results.Where(result => !result.Passes).Select(ContrastTests.Describe));
    }

    [Theory]
    [MemberData(nameof(ChromaticAccents))]
    public void Adjustment_keeps_the_hue_of_a_chromatic_system_accent(string systemAccent, ThemeVariant variant)
    {
        double hue = ColorMath.ToHsl(ColorMath.Parse(systemAccent)).Hue;

        double adjustedHue = ColorMath.ToHsl(Adjusted(systemAccent, variant)["Accent.Fill"]).Hue;

        double difference = Math.Abs(adjustedHue - hue);
        Assert.True(Math.Min(difference, 360 - difference) <= 6, $"Hue moved from {hue:F1} to {adjustedHue:F1}.");
    }

    [Fact]
    public void Light_theme_darkens_and_dark_theme_lightens_a_mid_tone_accent()
    {
        double original = ColorMath.ToHsl(ColorMath.Parse("#0078D4")).Lightness;

        Assert.True(ColorMath.ToHsl(Adjusted("#0078D4", ThemeVariant.Light)["Accent.Fill"]).Lightness <= original);
        Assert.True(ColorMath.ToHsl(Adjusted("#0078D4", ThemeVariant.Dark)["Accent.Fill"]).Lightness >= original);
    }

    [Fact]
    public void Only_accent_and_selection_tokens_change()
    {
        IReadOnlyDictionary<string, Color> adjusted = AccentAdjuster.Adjust(ColorMath.Parse("#C239B3"), ThemeVariant.Light, Repository.Tokens);

        Assert.Equal(AccentAdjuster.AdjustedTokens.Order(StringComparer.Ordinal), adjusted.Keys.Order(StringComparer.Ordinal));
    }

    private static Dictionary<string, Color> Adjusted(string systemAccent, ThemeVariant variant)
    {
        Dictionary<string, Color> colors = TokenColors.ForTheme(Repository.Tokens, variant);
        foreach ((string name, Color value) in AccentAdjuster.Adjust(ColorMath.Parse(systemAccent), variant, Repository.Tokens))
        {
            colors[name] = value;
        }

        return colors;
    }

    [Fact]
    public void Test_inputs_cover_every_thirty_degrees_of_hue()
    {
        HashSet<int> hues = [.. Inputs
            .Select(ColorMath.ToHsl)
            .Where(hsl => hsl.Saturation > 0.2)
            .Select(hsl => (int)Math.Round(hsl.Hue / 30, MidpointRounding.AwayFromZero) % 12)];

        Assert.Equal(12, hues.Count);
        Assert.Contains(Colors.Black, Inputs);
        Assert.Contains(Colors.White, Inputs);
        Assert.Contains(Inputs, color => ColorMath.ToHsl(color).Saturation == 0 && color != Colors.Black && color != Colors.White);
        Assert.Equal(Inputs.Length * 2, SystemAccents.Count);
    }
}
