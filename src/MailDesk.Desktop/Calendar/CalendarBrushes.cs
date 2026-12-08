using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 行事曆顏色在目前主題中的畫法：事件左側的色條是行事曆的顏色（與底色至少 3:1，不足時只調整明度），事件的底色是把它淡淡地混入內容底色
/// （上面的文字與底色至少 4.5:1）。沒有自訂顏色的行事曆使用設計系統的識別色。高對比主題不使用行事曆的顏色，一律是系統的文字色。
/// </summary>
internal static class CalendarBrushes
{
    /// <summary>事件底色混入行事曆顏色的比例上限。</summary>
    private const double FillAmount = 0.22;

    /// <summary>調整後的色條與事件底色。</summary>
    public static (Color Bar, Color Fill) Adjust(Color color, Color surface, Color text)
    {
        Color bar = Separate(color, surface, 3.0);
        double amount = FillAmount;
        Color fill = ColorMath.Mix(bar, surface, amount);
        while (amount > 0 && ColorMath.ContrastRatio(text, fill) < 4.5)
        {
            amount = Math.Max(0, Math.Round(amount - 0.02, 2));
            fill = ColorMath.Mix(bar, surface, amount);
        }

        return (bar, fill);
    }

    /// <summary>只調整明度（色相與飽和度不變），直到與底色的對比至少是 <paramref name="minimum"/>：淺色底往暗調，深色底往亮調。</summary>
    public static Color Separate(Color color, Color surface, double minimum)
    {
        if (ColorMath.ContrastRatio(color, surface) >= minimum)
        {
            return color;
        }

        (double hue, double saturation, double lightness) = ColorMath.ToHsl(color);
        double direction = ColorMath.RelativeLuminance(surface) > 0.5 ? -1 : 1;
        for (double value = lightness; value is >= 0 and <= 1; value += direction * 0.01)
        {
            Color shade = ColorMath.FromHsl(hue, saturation, value);
            if (ColorMath.ContrastRatio(shade, surface) >= minimum)
            {
                return shade;
            }
        }

        return direction < 0 ? Colors.Black : Colors.White;
    }

    /// <summary>行事曆的顏色本身（還沒有依主題調整）：自訂的顏色，或目前主題的識別色。</summary>
    public static Color BaseColor(CalendarColor color)
    {
        ArgumentNullException.ThrowIfNull(color);
        if (color.Hex is { } hex && ColorConverter.ConvertFromString(hex) is Color parsed)
        {
            return parsed;
        }

        return Application.Current?.TryFindResource($"Md.Brush.Identity.{color.Identity}") is SolidColorBrush brush ? brush.Color : Colors.SteelBlue;
    }

    /// <summary>目前主題中的色條或底色；高對比主題中色條是系統的文字色、底色是系統的視窗色。</summary>
    public static Brush For(CalendarColor color, Brush? surfaceBrush, bool fill)
    {
        if (SystemParameters.HighContrast)
        {
            return fill ? SystemColors.WindowBrush : SystemColors.WindowTextBrush;
        }

        Color surface = (surfaceBrush as SolidColorBrush)?.Color ?? Colors.White;
        Color text = (Application.Current?.TryFindResource("Md.Brush.Text.Primary") as SolidColorBrush)?.Color ?? Colors.Black;
        Color source = BaseColor(color);

        // 同一個行事曆的事件很多，每個主題的每種顏色只計算一次
        var key = (source, surface, text, fill);
        if (!Cache.TryGetValue(key, out Brush? brush))
        {
            if (Cache.Count > 256)
            {
                Cache.Clear();
            }

            (Color bar, Color tint) = Adjust(source, surface, text);
            var solid = new SolidColorBrush(fill ? tint : bar);
            solid.Freeze();
            brush = solid;
            Cache[key] = brush;
        }

        return brush;
    }

    /// <summary>算好的筆刷，以來源顏色、底色、文字色與用途為鍵；只在介面執行緒上使用。</summary>
    private static readonly Dictionary<(Color Source, Color Surface, Color Text, bool Fill), Brush> Cache = [];
}

/// <summary>
/// 把行事曆的顏色轉成目前主題中的筆刷。第二個值是內容的底色（元素以動態資源取得後繫結過來），主題切換時它改變，筆刷跟著重新計算。
/// 參數是 <c>Fill</c> 時傳回事件的底色，否則是色條。
/// </summary>
internal sealed class CalendarColorBrushConverter : IMultiValueConverter
{
    public static CalendarColorBrushConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [CalendarColor color, ..]
            ? CalendarBrushes.For(color, values.Length > 1 ? values[1] as Brush : null, parameter as string == "Fill")
            : Brushes.Transparent;

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
