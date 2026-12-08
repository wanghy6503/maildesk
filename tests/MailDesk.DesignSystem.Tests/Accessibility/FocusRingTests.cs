using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Accessibility;

/// <summary>
/// 鍵盤焦點框在淺色、深色與高對比下都看得見：與內容表面有足夠的對比（非文字元素至少 3:1），
/// 高對比時使用系統的視窗文字色，與系統的視窗底色相同對比，跟著使用者選的配色走。
/// </summary>
public sealed class FocusRingTests
{
    private static readonly AppearanceSettings Light = AppearanceSettings.Default with { Theme = ThemePreference.Light };

    [Theory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public void The_focus_ring_stands_out_from_the_content_surface(ThemePreference theme)
    {
        (Color ring, Color surface) = WpfThread.Invoke(service =>
        {
            AppearanceSettings original = service.Settings;
            try
            {
                service.Apply(Light with { Theme = theme });
                return (Brush("Md.Brush.Focus.Ring"), Brush("Md.Brush.Surface.Content"));
            }
            finally
            {
                service.Apply(original);
            }
        });

        Assert.True(ColorMath.ContrastRatio(ring, surface) >= 3.0, $"The focus ring {ring} has too little contrast with {surface}.");
    }

    [Fact]
    public void In_high_contrast_the_focus_ring_uses_the_system_window_text_colour()
    {
        (Color ring, Color surface) = WpfThread.Invoke(service =>
        {
            AppearanceSettings original = service.Settings;
            try
            {
                service.Apply(Light with { Theme = ThemePreference.HighContrast });
                return (Brush("Md.Brush.Focus.Ring"), Brush("Md.Brush.Surface.Content"));
            }
            finally
            {
                service.Apply(original);
            }
        });

        Assert.Equal(SystemColors.WindowTextColor, ring);
        Assert.Equal(SystemColors.WindowColor, surface);
    }

    private static Color Brush(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;
}
