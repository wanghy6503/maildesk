using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

public sealed class RuntimeTokenValuesTests
{
    private static readonly Dictionary<string, Color> NoAccent = [];

    [Fact]
    public void Type_ramp_is_multiplied_by_the_font_scale()
    {
        ResourceDictionary values = WpfThread.Invoke(_ => RuntimeTokenValues.Create(Repository.Tokens, NoAccent, 1.5, animationsEnabled: true));

        Assert.Equal(21.0, values["Md.Font.Body.Size"]);
        Assert.Equal(30.0, values["Md.Font.Body.LineHeight"]);
        Assert.Equal(24.0, values["Md.Font.Subtitle.Size"]);
    }

    [Fact]
    public void The_single_line_mail_row_threshold_is_multiplied_by_the_font_scale()
    {
        ResourceDictionary values = WpfThread.Invoke(_ => RuntimeTokenValues.Create(Repository.Tokens, NoAccent, 1.5, animationsEnabled: true));

        Assert.Equal(840.0, values["Md.Layout.MailRowWideLayoutMinWidth"]);
    }

    [Fact]
    public void Motion_durations_are_left_to_the_generated_tokens_while_animations_are_on()
    {
        ResourceDictionary values = WpfThread.Invoke(_ => RuntimeTokenValues.Create(Repository.Tokens, NoAccent, 1.0, animationsEnabled: true));

        Assert.DoesNotContain(values.Keys.Cast<string>(), key => key.StartsWith("Md.Motion.", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_motion_duration_becomes_zero_when_the_system_has_animations_turned_off()
    {
        ResourceDictionary values = WpfThread.Invoke(_ => RuntimeTokenValues.Create(Repository.Tokens, NoAccent, 1.0, animationsEnabled: false));

        Assert.NotEmpty(Repository.Tokens.MotionDurations);
        Assert.All(Repository.Tokens.MotionDurations, duration => Assert.Equal(new Duration(TimeSpan.Zero), values[$"Md.Motion.{duration.Name}"]));

        // 緩動函式不是時間，不需要也不應該被覆寫
        Assert.DoesNotContain(values.Keys.Cast<string>(), key => key.StartsWith("Md.Motion.Ease.", StringComparison.Ordinal));
    }

    [Fact]
    public void Adjusted_accent_colors_are_provided_as_both_color_and_brush()
    {
        Color accent = Color.FromRgb(0x10, 0x60, 0x30);

        (object color, Color brush, bool frozen) = WpfThread.Invoke(_ =>
        {
            ResourceDictionary values = RuntimeTokenValues.Create(Repository.Tokens, new Dictionary<string, Color> { ["Accent.Fill"] = accent }, 1.0, animationsEnabled: true);
            var solid = (SolidColorBrush)values["Md.Brush.Accent.Fill"];
            return (values["Md.Color.Accent.Fill"], solid.Color, solid.IsFrozen);
        });

        Assert.Equal(accent, color);
        Assert.Equal(accent, brush);
        Assert.True(frozen, "Brushes shared through resources must be frozen so that any thread and any element can use them.");
    }
}
