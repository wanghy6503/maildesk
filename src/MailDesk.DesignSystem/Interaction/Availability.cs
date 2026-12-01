using System.Windows;
using System.Windows.Automation;

namespace MailDesk.DesignSystem.Interaction;

/// <summary>
/// 標示一個控制項代表的命令目前不能執行，以及原因。
/// </summary>
/// <remarks>
/// 與把控制項設為停用不同：不可用的控制項外觀是停用的，但仍然可以用鍵盤到達，
/// 輔助技術與工具提示能取得原因。使用者仍然啟動它時，由命令系統回應並說明原因，
/// 所以這裡不攔截輸入，只負責外觀與說明。
/// </remarks>
public static class Availability
{
    /// <summary>不可用的原因，給使用者看的文字；空白表示可用。</summary>
    public static readonly DependencyProperty ReasonProperty = DependencyProperty.RegisterAttached(
        "Reason", typeof(string), typeof(Availability), new PropertyMetadata(null, OnReasonChanged));

    private static readonly DependencyPropertyKey IsUnavailableKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsUnavailable", typeof(bool), typeof(Availability), new PropertyMetadata(false));

    /// <summary>樣式以這個屬性作為觸發條件。</summary>
    public static readonly DependencyProperty IsUnavailableProperty = IsUnavailableKey.DependencyProperty;

    public static string? GetReason(DependencyObject element) => (string?)element.GetValue(ReasonProperty);

    public static void SetReason(DependencyObject element, string? value) => element.SetValue(ReasonProperty, value);

    public static bool GetIsUnavailable(DependencyObject element) => (bool)element.GetValue(IsUnavailableProperty);

    private static void OnReasonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        string? reason = (string?)e.NewValue;
        bool unavailable = !string.IsNullOrWhiteSpace(reason);
        d.SetValue(IsUnavailableKey, unavailable);

        if (unavailable)
        {
            AutomationProperties.SetHelpText(d, reason);
        }
        else
        {
            d.ClearValue(AutomationProperties.HelpTextProperty);
        }
    }
}
