using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 只有在執行期才知道實際值的 token：調整後的系統強調色、乘上字級倍率的字階，
/// 以及系統關閉動畫效果時歸零的動態時間。這份字典排在產生的 token 字典之後，同名的鍵以這裡為準。
/// </summary>
public static class RuntimeTokenValues
{
    /// <param name="tokens">設計 tokens 的來源。</param>
    /// <param name="accent">要覆寫的強調色相關 token；沒有要覆寫的時候是空的。</param>
    /// <param name="fontScale">字級倍率。</param>
    /// <param name="animationsEnabled">系統是否允許動畫效果。</param>
    public static ResourceDictionary Create(DesignTokens tokens, IReadOnlyDictionary<string, Color> accent, double fontScale, bool animationsEnabled)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(accent);

        var dictionary = new ResourceDictionary();
        foreach ((string name, Color value) in accent)
        {
            var brush = new SolidColorBrush(value);
            brush.Freeze();
            dictionary[$"Md.Color.{name}"] = value;
            dictionary[$"Md.Brush.{name}"] = brush;
        }

        foreach (TypeRampStep step in tokens.TypeRamp)
        {
            dictionary[$"Md.Font.{step.Name}.Size"] = step.Size * fontScale;
            dictionary[$"Md.Font.{step.Name}.LineHeight"] = step.LineHeight * fontScale;
        }

        // 郵件列改用單行版型的寬度門檻：字級放大時同樣的寬度放得下的文字變少，門檻跟著放大
        NamedValue wideRow = tokens.Layout.Single(value => value.Name == "MailRowWideLayoutMinWidth");
        dictionary["Md.Layout.MailRowWideLayoutMinWidth"] = wideRow.Value * fontScale;

        if (!animationsEnabled)
        {
            // 使用者在系統設定關閉了動畫效果：所有轉場立即完成，樣式不需要各自判斷
            foreach (NamedValue duration in tokens.MotionDurations)
            {
                dictionary[$"Md.Motion.{duration.Name}"] = new Duration(TimeSpan.Zero);
            }
        }

        return dictionary;
    }
}
