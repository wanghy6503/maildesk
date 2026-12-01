using System.Globalization;
using System.Text;
using System.Windows.Media;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 網頁內容使用的 CSS 變數。名稱是來源檔的名稱轉成小寫、以連字號分隔並加上 <c>--md-</c>，
/// 例如 <c>Surface.Content</c> 是 <c>--md-surface-content</c>、密度的 <c>MailRowHeight</c> 是 <c>--md-density-mail-row-height</c>。
/// 版面尺寸只用在 WPF 的外殼，不輸出。
/// </summary>
public static class CssVariables
{
    private static readonly string[] GenericFontFamilies = ["serif", "sans-serif", "monospace", "system-ui", "cursive", "fantasy"];

    /// <summary>色彩 token 的變數，順序與來源檔相同。</summary>
    public static IEnumerable<KeyValuePair<string, string>> ForColors(DesignTokens tokens, IReadOnlyDictionary<string, Color> colors) =>
        tokens.Colors.Select(token => Variable(ColorMath.ToCss(colors[token.Name]), token.Name));

    /// <summary>
    /// 字型、間距、圓角、線條、圖示、頭像、動態與密度的變數；字階的尺寸與行高乘上字級倍率，
    /// 系統關閉動畫效果時動態時間一律為 0。
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> ForMetrics(DesignTokens tokens, double fontScale, string density, bool animationsEnabled = true)
    {
        yield return Variable(FontFamily(tokens.UiFontFamily), "font", "family", "ui");
        yield return Variable(FontFamily(tokens.MonoFontFamily), "font", "family", "mono");
        foreach (TypeRampStep step in tokens.TypeRamp)
        {
            yield return Variable(Pixels(step.Size * fontScale), "font", step.Name, "size");
            yield return Variable(Pixels(step.LineHeight * fontScale), "font", step.Name, "LineHeight");
            yield return Variable(Number(step.Weight), "font", step.Name, "weight");
        }

        foreach (double step in tokens.SpaceSteps)
        {
            yield return Variable(Pixels(step), "space", Number(step));
        }

        foreach ((string group, IReadOnlyList<NamedValue> values) in new[]
        {
            ("radius", tokens.Radius), ("stroke", tokens.Stroke), ("icon", tokens.Icon), ("avatar", tokens.Avatar),
        })
        {
            foreach (NamedValue value in values)
            {
                yield return Variable(Pixels(value.Value), group, value.Name);
            }
        }

        foreach (NamedValue duration in tokens.MotionDurations)
        {
            yield return Variable(Number(animationsEnabled ? duration.Value : 0) + "ms", "motion", duration.Name);
        }

        foreach (EasingCurve easing in tokens.MotionEasings)
        {
            yield return Variable(
                $"cubic-bezier({Number(easing.X1)}, {Number(easing.Y1)}, {Number(easing.X2)}, {Number(easing.Y2)})",
                "motion", "ease", easing.Name);
        }

        foreach (NamedValue value in tokens.Density(density).Values)
        {
            yield return Variable(Pixels(value.Value), "density", value.Name);
        }
    }

    /// <summary>組成一個 CSS 規則區塊，每個變數一行。</summary>
    public static string ToRule(string selector, IEnumerable<KeyValuePair<string, string>> variables)
    {
        var builder = new StringBuilder();
        builder.Append(selector).Append(" {\n");
        foreach ((string name, string value) in variables)
        {
            builder.Append("  ").Append(name).Append(": ").Append(value).Append(";\n");
        }

        return builder.Append("}\n").ToString();
    }

    /// <summary>把名稱的各個部分轉成變數名稱：以點號分隔的部分與大寫開頭的單字都以連字號分隔。</summary>
    public static string Name(params string[] parts)
    {
        var builder = new StringBuilder("--md");
        foreach (string segment in parts.SelectMany(part => part.Split('.')))
        {
            builder.Append('-');
            for (int i = 0; i < segment.Length; i++)
            {
                char character = segment[i];
                if (i > 0 && char.IsUpper(character))
                {
                    builder.Append('-');
                }

                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    private static KeyValuePair<string, string> Variable(string value, params string[] parts) => new(Name(parts), value);

    private static string FontFamily(IEnumerable<string> families) => string.Join(", ", families.Select(family =>
        GenericFontFamilies.Contains(family) ? family : $"\"{family}\""));

    private static string Pixels(double value) => Number(value) + "px";

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
