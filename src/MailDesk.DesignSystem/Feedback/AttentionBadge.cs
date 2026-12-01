using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 標題列的「需要處理」標記：圖示加上強調變體的數量徽章。數量為零時不佔位置；超過 999 顯示「999+」。
/// 輔助名稱與工具提示由呼叫端以 <c>AutomationProperties.Name</c> 與 <c>ToolTip</c> 提供。
/// </summary>
public class AttentionBadge : Button
{
    /// <summary>徽章能完整顯示的最大數量。</summary>
    public const int MaxDisplayedCount = 999;

    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(AttentionBadge), new PropertyMetadata(0, OnCountChanged, (_, value) => Math.Max(0, (int)value)));

    private static readonly DependencyPropertyKey CountTextKey = DependencyProperty.RegisterReadOnly(
        nameof(CountText), typeof(string), typeof(AttentionBadge), new PropertyMetadata("0"));

    public static readonly DependencyProperty CountTextProperty = CountTextKey.DependencyProperty;

    static AttentionBadge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(AttentionBadge), new FrameworkPropertyMetadata(typeof(AttentionBadge)));
    }

    public int Count
    {
        get => (int)GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    /// <summary>徽章上的文字。</summary>
    public string CountText => (string)GetValue(CountTextProperty);

    private static void OnCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        int count = (int)e.NewValue;
        d.SetValue(CountTextKey, count > MaxDisplayedCount
            ? MaxDisplayedCount.ToString(CultureInfo.CurrentCulture) + "+"
            : count.ToString(CultureInfo.CurrentCulture));
    }
}
