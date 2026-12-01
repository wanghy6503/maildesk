using System.Windows.Media;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

public sealed class ContrastTests
{
    [Theory]
    [InlineData(ThemeVariant.Light)]
    [InlineData(ThemeVariant.Dark)]
    public void Every_contrast_pair_in_the_token_source_meets_its_minimum(ThemeVariant variant)
    {
        IReadOnlyList<ContrastResult> results = ContrastEvaluator.Evaluate(Repository.Tokens, TokenColors.ForTheme(Repository.Tokens, variant));

        Assert.Equal(145, results.Count);
        Assert.Empty(results.Where(result => !result.Passes).Select(Describe));
    }

    [Theory]
    [InlineData(ThemeVariant.Light, "Text.Tertiary", 4.81)]
    [InlineData(ThemeVariant.Light, "Border.Control", 3.28)]
    [InlineData(ThemeVariant.Light, "Text.Primary", 12.16)]
    [InlineData(ThemeVariant.Light, "Text.OnIdentity", 4.91)]
    [InlineData(ThemeVariant.Dark, "Text.Tertiary", 4.89)]
    [InlineData(ThemeVariant.Dark, "Border.Control", 3.28)]
    [InlineData(ThemeVariant.Dark, "Accent.Text", 4.59)]
    [InlineData(ThemeVariant.Dark, "Text.OnAccent", 7.37)]
    public void Lowest_ratio_of_a_foreground_matches_the_published_value(ThemeVariant variant, string foreground, double expected)
    {
        double lowest = ContrastEvaluator.Evaluate(Repository.Tokens, TokenColors.ForTheme(Repository.Tokens, variant))
            .Where(result => result.Foreground == foreground)
            .Min(result => result.Ratio);

        Assert.Equal(expected, Math.Round(lowest, 2));
    }

    [Theory]
    [InlineData("#FFFFFF", "#000000", 21.0)]
    [InlineData("#777777", "#FFFFFF", 4.48)]
    [InlineData("#2257D6", "#FFFFFF", 6.17)]
    public void Contrast_ratio_follows_the_relative_luminance_formula(string first, string second, double expected)
    {
        Assert.Equal(expected, Math.Round(ColorMath.ContrastRatio(ColorMath.Parse(first), ColorMath.Parse(second)), 2));
    }

    [Fact]
    public void Translucent_overlay_is_composited_onto_the_background_before_measuring()
    {
        Color composed = ColorMath.Composite(ColorMath.Parse("#80000000"), Colors.White);

        Assert.Equal(Color.FromRgb(127, 127, 127), composed);
    }

    internal static string Describe(ContrastResult result) =>
        $"{result.Foreground} on {result.Background}{(result.Overlay is null ? "" : " + " + result.Overlay)}: {result.Ratio:F2} < {result.Minimum}";
}
