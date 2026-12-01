using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

public sealed class CssVariablesTests
{
    [Theory]
    [InlineData(new[] { "Surface.Content" }, "--md-surface-content")]
    [InlineData(new[] { "Text.OnAccent" }, "--md-text-on-accent")]
    [InlineData(new[] { "Identity.1" }, "--md-identity-1")]
    [InlineData(new[] { "font", "BodyStrong", "LineHeight" }, "--md-font-body-strong-line-height")]
    [InlineData(new[] { "density", "MailRowHeight" }, "--md-density-mail-row-height")]
    [InlineData(new[] { "motion", "ease", "Enter" }, "--md-motion-ease-enter")]
    public void Name_is_the_token_name_in_lower_case_separated_by_hyphens(string[] parts, string expected)
    {
        Assert.Equal(expected, CssVariables.Name(parts));
    }

    [Theory]
    [InlineData("#EEF1F5", "#EEF1F5")]
    [InlineData("#66101828", "rgb(16 24 40 / 0.4)")]
    [InlineData("#12FFFFFF", "rgb(255 255 255 / 0.071)")]
    public void Translucent_colors_are_written_with_an_alpha_channel(string token, string expected)
    {
        Assert.Equal(expected, ColorMath.ToCss(ColorMath.Parse(token)));
    }

    [Fact]
    public void Layout_tokens_are_not_exported()
    {
        IEnumerable<string> names = CssVariables.ForMetrics(Repository.Tokens, 1.0, "Standard").Select(variable => variable.Key);

        Assert.DoesNotContain(names, name => name.StartsWith("--md-layout", StringComparison.Ordinal));
        Assert.Contains("--md-space-48", names);
        Assert.Contains("--md-avatar-large", names);
    }

    [Fact]
    public void Motion_durations_are_zero_when_the_system_has_animations_turned_off()
    {
        Dictionary<string, string> enabled = CssVariables.ForMetrics(Repository.Tokens, 1.0, "Standard").ToDictionary();
        Dictionary<string, string> disabled = CssVariables.ForMetrics(Repository.Tokens, 1.0, "Standard", animationsEnabled: false).ToDictionary();

        Assert.Equal("83ms", enabled["--md-motion-fast"]);
        Assert.Equal("167ms", enabled["--md-motion-normal"]);
        Assert.Equal("250ms", enabled["--md-motion-slow"]);
        Assert.All(["--md-motion-fast", "--md-motion-normal", "--md-motion-slow"], name => Assert.Equal("0ms", disabled[name]));

        // 只有時間歸零，其餘變數不受影響
        Assert.Equal(enabled.Keys, disabled.Keys);
        Assert.Equal(enabled["--md-motion-ease-enter"], disabled["--md-motion-ease-enter"]);
    }
}
