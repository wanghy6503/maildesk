using System.Globalization;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Theming;

/// <summary>色彩的解析、格式化與 W3C 的相對亮度與對比計算。</summary>
public static class ColorMath
{
    /// <summary>解析 <c>#RRGGBB</c> 或 <c>#AARRGGBB</c>。</summary>
    public static Color Parse(string text)
    {
        if (text.Length is not (7 or 9) || text[0] != '#'
            || !uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            throw new FormatException($"'{text}' is not a #RRGGBB or #AARRGGBB color.");
        }

        if (text.Length == 7)
        {
            value |= 0xFF000000;
        }

        return Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    public static bool IsColorLiteral(string text) => text.StartsWith('#');

    /// <summary>XAML 的寫法：不透明時 <c>#RRGGBB</c>，帶透明度時 <c>#AARRGGBB</c>。</summary>
    public static string ToXaml(Color color) => color.A == 0xFF
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>CSS 的寫法：不透明時 <c>#RRGGBB</c>，帶透明度時 <c>rgb(r g b / a)</c>。</summary>
    public static string ToCss(Color color) => color.A == 0xFF
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : string.Create(CultureInfo.InvariantCulture, $"rgb({color.R} {color.G} {color.B} / {Math.Round(color.A / 255.0, 3):0.###})");

    /// <summary>W3C 定義的相對亮度，只看不透明的色值。</summary>
    public static double RelativeLuminance(Color color) =>
        (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

    /// <summary>兩個不透明色的對比，介於 1 到 21。</summary>
    public static double ContrastRatio(Color first, Color second)
    {
        double a = RelativeLuminance(first);
        double b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>把帶透明度的上層色疊在不透明的下層色上，得到肉眼看到的不透明色。</summary>
    public static Color Composite(Color top, Color bottom)
    {
        double alpha = top.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round((top.R * alpha) + (bottom.R * (1 - alpha))),
            (byte)Math.Round((top.G * alpha) + (bottom.G * (1 - alpha))),
            (byte)Math.Round((top.B * alpha) + (bottom.B * (1 - alpha))));
    }

    /// <summary>把 <paramref name="color"/> 以 <paramref name="amount"/> 的比例混入 <paramref name="baseColor"/>。</summary>
    public static Color Mix(Color color, Color baseColor, double amount) =>
        Composite(Color.FromArgb((byte)Math.Round(amount * 255), color.R, color.G, color.B), baseColor);

    /// <summary>轉成 HSL；色相以度表示，飽和度與明度介於 0 到 1。</summary>
    public static (double Hue, double Saturation, double Lightness) ToHsl(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double lightness = (max + min) / 2;
        double delta = max - min;
        if (delta == 0)
        {
            return (0, 0, lightness);
        }

        double saturation = delta / (1 - Math.Abs((2 * lightness) - 1));
        double hue = max == r ? 60 * (((g - b) / delta) % 6)
            : max == g ? 60 * (((b - r) / delta) + 2)
            : 60 * (((r - g) / delta) + 4);
        return (hue < 0 ? hue + 360 : hue, saturation, lightness);
    }

    public static Color FromHsl(double hue, double saturation, double lightness)
    {
        lightness = Math.Clamp(lightness, 0, 1);
        double chroma = (1 - Math.Abs((2 * lightness) - 1)) * saturation;
        double x = chroma * (1 - Math.Abs(((hue / 60) % 2) - 1));
        double m = lightness - (chroma / 2);
        (double r, double g, double b) = hue switch
        {
            < 60 => (chroma, x, 0.0),
            < 120 => (x, chroma, 0.0),
            < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma),
            < 300 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        return Color.FromRgb(ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static double Linear(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
