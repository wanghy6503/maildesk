using System.Windows.Media;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 把 Windows 的強調色調整成符合對比要求的強調色 tokens。
/// 調整只改變 HSL 的明度、不改變色相與飽和度：淺色主題往暗調、深色主題往亮調，直到每一個對比規則都通過。
/// </summary>
public static class AccentAdjuster
{
    /// <summary>每次嘗試移動的明度。</summary>
    private const double LightnessStep = 0.01;

    /// <summary>滑過與按下比強調色再往同方向移動一階與兩階的明度。</summary>
    private const double StateStep = 0.06;

    /// <summary>混入比例每次降低的幅度（乘在下列的初始比例上）。</summary>
    private const double MixReductionStep = 0.1;

    private static readonly Color LightOnAccent = Colors.White;
    private static readonly Color DarkOnAccent = ColorMath.Parse("#0D1626");

    /// <summary>調整後會改變的 token。其餘 token 維持來源檔的值。</summary>
    public static IReadOnlyList<string> AdjustedTokens { get; } =
    [
        "Accent.Fill", "Accent.FillHover", "Accent.FillPressed", "Accent.Text", "Text.OnAccent",
        "Accent.Subtle", "Surface.Selected", "Surface.SelectedHover", "Focus.Ring", "Selection.Indicator",
    ];

    /// <summary>
    /// 依序執行：強調色對內容、視窗與選取底色至少 3:1；強調色文字至少 4.5:1；滑過與按下各再移動一階；
    /// 在白色與深色之間選出強調色上的文字（也要在破壞性按鈕上成立，因為兩者共用同一個 token）；
    /// 最後把強調色混入內容底色得到淡色底與選取底色，比例不足以通過對比時逐步降低。
    /// 任一步驟無法成立時，強調色再往同方向移動一步重新開始。
    /// </summary>
    /// <returns>調整過的 token 與它們的色值。</returns>
    public static IReadOnlyDictionary<string, Color> Adjust(Color systemAccent, ThemeVariant variant, DesignTokens tokens)
    {
        if (variant == ThemeVariant.HighContrast)
        {
            throw new ArgumentException("High contrast themes use system colors and never take an accent color.", nameof(variant));
        }

        Dictionary<string, Color> colors = TokenColors.ForTheme(tokens, variant);
        Color[] references = [colors["Surface.Content"], colors["Surface.Window"], colors["Surface.Selected"]];
        double direction = variant == ThemeVariant.Light ? -1 : 1;
        (double hue, double saturation, double lightness) = ColorMath.ToHsl(systemAccent);
        (double Subtle, double Selected, double SelectedHover) mix = variant == ThemeVariant.Light ? (0.10, 0.16, 0.22) : (0.14, 0.20, 0.28);

        for (double start = lightness; start is >= 0 and <= 1; start += direction * LightnessStep)
        {
            double fillLightness = Advance(start, direction, value => MeetsAll(Shade(value), references, 3.0));
            double textLightness = Advance(fillLightness, direction, value => MeetsAll(Shade(value), references, 4.5));
            Color fill = Shade(fillLightness);
            Color hover = Shade(fillLightness + (direction * StateStep));
            Color pressed = Shade(fillLightness + (direction * StateStep * 2));

            Color[] accentSurfaces = [fill, hover, pressed, colors["Status.Danger.Fill"]];
            Color onAccent = MinimumContrast(LightOnAccent, accentSurfaces) >= MinimumContrast(DarkOnAccent, accentSurfaces)
                ? LightOnAccent
                : DarkOnAccent;
            if (MinimumContrast(onAccent, accentSurfaces) < 4.5)
            {
                start = fillLightness;
                continue;
            }

            Color content = colors["Surface.Content"];
            for (double factor = 1; factor >= 0; factor = Math.Round(factor - MixReductionStep, 2))
            {
                var adjusted = new Dictionary<string, Color>
                {
                    ["Accent.Fill"] = fill,
                    ["Accent.FillHover"] = hover,
                    ["Accent.FillPressed"] = pressed,
                    ["Accent.Text"] = Shade(textLightness),
                    ["Text.OnAccent"] = onAccent,
                    ["Accent.Subtle"] = ColorMath.Mix(fill, content, mix.Subtle * factor),
                    ["Surface.Selected"] = ColorMath.Mix(fill, content, mix.Selected * factor),
                    ["Surface.SelectedHover"] = ColorMath.Mix(fill, content, mix.SelectedHover * factor),
                    ["Focus.Ring"] = fill,
                    ["Selection.Indicator"] = fill,
                };

                Dictionary<string, Color> candidate = new(colors);
                foreach ((string name, Color value) in adjusted)
                {
                    candidate[name] = value;
                }

                if (ContrastEvaluator.Evaluate(tokens, candidate).All(result => result.Passes))
                {
                    return adjusted;
                }
            }

            start = fillLightness;
        }

        throw new InvalidOperationException($"No lightness of {systemAccent} satisfies the contrast rules of the {variant} theme.");

        Color Shade(double value) => ColorMath.FromHsl(hue, saturation, value);
    }

    private static double Advance(double lightness, double direction, Func<double, bool> isSatisfied)
    {
        while (!isSatisfied(lightness) && lightness + (direction * LightnessStep) is >= 0 and <= 1)
        {
            lightness += direction * LightnessStep;
        }

        return isSatisfied(lightness) ? lightness : Math.Clamp(Math.Round(lightness), 0, 1);
    }

    private static bool MeetsAll(Color color, Color[] backgrounds, double minimum) =>
        backgrounds.All(background => ColorMath.ContrastRatio(color, background) >= minimum);

    private static double MinimumContrast(Color text, Color[] backgrounds) =>
        backgrounds.Min(background => ColorMath.ContrastRatio(text, background));
}
