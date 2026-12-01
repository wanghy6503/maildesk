using System.Windows.Media.Animation;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 與 CSS 的 <c>cubic-bezier(x1, y1, x2, y2)</c> 相同的緩動函式，讓 WPF 的動畫與網頁內容使用同一條曲線。
/// 曲線的起點固定在 (0, 0)、終點固定在 (1, 1)。
/// </summary>
public sealed class CubicBezierEasing : IEasingFunction
{
    public double X1 { get; set; }

    public double Y1 { get; set; }

    public double X2 { get; set; }

    public double Y2 { get; set; }

    public double Ease(double normalizedTime)
    {
        if (normalizedTime <= 0 || normalizedTime >= 1)
        {
            return Math.Clamp(normalizedTime, 0, 1);
        }

        // 曲線的 x 對參數單調遞增（控制點的 x 介於 0 與 1），以二分法找出 x 等於時間的參數
        double low = 0;
        double high = 1;
        double parameter = normalizedTime;
        for (int i = 0; i < 32; i++)
        {
            parameter = (low + high) / 2;
            if (Bezier(parameter, X1, X2) < normalizedTime)
            {
                low = parameter;
            }
            else
            {
                high = parameter;
            }
        }

        return Bezier(parameter, Y1, Y2);
    }

    private static double Bezier(double t, double first, double second)
    {
        double inverse = 1 - t;
        return (3 * inverse * inverse * t * first) + (3 * inverse * t * t * second) + (t * t * t);
    }
}
