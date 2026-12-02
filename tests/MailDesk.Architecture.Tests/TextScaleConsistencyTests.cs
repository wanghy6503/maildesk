using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Tokens;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Shell;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 字級倍率在兩層各有一份：設計系統以它產生字階，呈現層以它放大版面的門檻值。
/// 呈現層不參考設計系統，兩份數值因此只能在同時看得到兩邊的地方比對。
/// </summary>
public sealed class TextScaleConsistencyTests
{
    [Theory]
    [InlineData(TextSize.Small, FontScale.Small)]
    [InlineData(TextSize.Standard, FontScale.Standard)]
    [InlineData(TextSize.Large, FontScale.Large)]
    [InlineData(TextSize.ExtraLarge, FontScale.ExtraLarge)]
    [InlineData(TextSize.Largest, FontScale.Largest)]
    public void The_layout_scale_of_a_text_size_is_the_design_system_font_scale_of_the_same_name(TextSize size, FontScale scale)
    {
        Assert.Equal(size.ToString(), scale.ToString());
        Assert.Equal(DesignTokens.Default.FontScale(scale.ToString()), LayoutAdaptation.TextScale(size));
    }

    [Fact]
    public void Every_design_system_font_scale_has_a_text_size_preference()
    {
        Assert.Equal(
            [.. Enum.GetNames<FontScale>().Order(StringComparer.Ordinal)],
            [.. Enum.GetNames<TextSize>().Order(StringComparer.Ordinal)]);
    }
}
