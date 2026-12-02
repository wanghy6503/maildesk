using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Controls;

/// <summary>徽章的外觀。</summary>
public enum BadgeKind
{
    /// <summary>一般的數量。</summary>
    Count,

    /// <summary>需要注意的數量，以強調色呈現。</summary>
    Attention,

    /// <summary>只有一個圓點，不顯示數量。</summary>
    Dot,
}

/// <summary>
/// 數量徽章。超過 <see cref="MaximumShown"/> 時顯示「999+」；數量不大於 0 時不顯示（圓點變體除外）。
/// </summary>
/// <remarks>
/// 徽章本身不能取得焦點。輔助技術讀到的名稱預設是畫面上的數字；數字的意義（例如「未讀」）
/// 由呼叫端以 <c>AutomationProperties.Name</c> 提供，圓點變體則一定要提供。
/// </remarks>
public class Badge : Control
{
    /// <summary>直接顯示的最大數量。</summary>
    public const int MaximumShown = 999;

    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(Badge), new PropertyMetadata(0, OnCountChanged));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(BadgeKind), typeof(Badge), new PropertyMetadata(BadgeKind.Count, OnCountChanged));

    private static readonly DependencyPropertyKey TextKey = DependencyProperty.RegisterReadOnly(
        nameof(Text), typeof(string), typeof(Badge), new PropertyMetadata(Format(0)));

    private static readonly DependencyPropertyKey IsEmptyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsEmpty), typeof(bool), typeof(Badge), new PropertyMetadata(true));

    public static readonly DependencyProperty TextProperty = TextKey.DependencyProperty;

    /// <summary>樣式在沒有東西可顯示時把徽章收合，不佔版面。</summary>
    public static readonly DependencyProperty IsEmptyProperty = IsEmptyKey.DependencyProperty;

    static Badge()
    {
        FocusableProperty.OverrideMetadata(typeof(Badge), new FrameworkPropertyMetadata(false));
    }

    public int Count
    {
        get => (int)GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    public BadgeKind Kind
    {
        get => (BadgeKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>畫面上的文字。</summary>
    public string Text => (string)GetValue(TextProperty);

    /// <summary>數量不大於 0 的數量徽章沒有東西可顯示；圓點變體永遠有。</summary>
    public bool IsEmpty => (bool)GetValue(IsEmptyProperty);

    /// <summary>數量在徽章上的寫法：超過 <see cref="MaximumShown"/> 時是「999+」，負數視為 0。</summary>
    public static string Format(int count) =>
        count > MaximumShown
            ? MaximumShown.ToString(CultureInfo.CurrentCulture) + "+"
            : Math.Max(count, 0).ToString(CultureInfo.CurrentCulture);

    protected override AutomationPeer OnCreateAutomationPeer() => new BadgeAutomationPeer(this);

    private static void OnCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var badge = (Badge)d;
        badge.SetValue(TextKey, Format(badge.Count));
        badge.SetValue(IsEmptyKey, badge.Kind != BadgeKind.Dot && badge.Count <= 0);
    }

    private sealed class BadgeAutomationPeer(Badge owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(Badge);

        protected override string GetNameCore()
        {
            string name = base.GetNameCore();
            var badge = (Badge)Owner;
            return name.Length > 0 || badge.Kind == BadgeKind.Dot ? name : badge.Text;
        }
    }
}
