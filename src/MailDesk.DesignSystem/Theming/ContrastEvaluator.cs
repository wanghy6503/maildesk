using System.Windows.Media;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Theming;

/// <summary>一組前景、背景與疊加圖層的對比結果。</summary>
public sealed record ContrastResult(string Foreground, string Background, string? Overlay, double Ratio, double Minimum)
{
    public bool Passes => Ratio >= Minimum;
}

/// <summary>依來源檔的對比規則，計算一組色值下的每一個配對。</summary>
public static class ContrastEvaluator
{
    /// <summary>
    /// 逐列展開對比規則：狀態圖層先疊在背景上，前景再疊在結果上，兩者都合成為不透明色後才計算對比。
    /// </summary>
    public static IReadOnlyList<ContrastResult> Evaluate(DesignTokens tokens, IReadOnlyDictionary<string, Color> colors)
    {
        var results = new List<ContrastResult>();
        foreach (ContrastRule rule in tokens.ContrastRules)
        {
            foreach (string foreground in rule.Foregrounds)
            {
                foreach (string background in rule.Backgrounds)
                {
                    foreach (string? overlay in rule.Overlays)
                    {
                        Color surface = overlay is null ? colors[background] : ColorMath.Composite(colors[overlay], colors[background]);
                        Color text = ColorMath.Composite(colors[foreground], surface);
                        results.Add(new ContrastResult(foreground, background, overlay, ColorMath.ContrastRatio(text, surface), rule.Minimum));
                    }
                }
            }
        }

        return results;
    }
}
