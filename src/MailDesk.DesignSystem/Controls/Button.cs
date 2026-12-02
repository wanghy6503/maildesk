using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 可以進入忙碌狀態的按鈕。忙碌時樣式以進度環取代內容並保留原本的寬度，
/// 任何方式的再次觸發（滑鼠、鍵盤、輔助技術的叫用）都不會引發點擊與命令。
/// </summary>
/// <remarks>
/// 忙碌時按鈕仍然可以取得焦點，焦點不會因為按鈕進入忙碌而跳走；輔助技術以項目狀態得知目前在處理中。
/// </remarks>
public class Button : System.Windows.Controls.Button
{
    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(Button), new PropertyMetadata(false, OnIsBusyChanged));

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    protected override void OnClick()
    {
        if (!IsBusy)
        {
            base.OnClick();
        }
    }

    private static void OnIsBusyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var button = (Button)d;
        string before = AutomationProperties.GetItemStatus(button);
        if ((bool)e.NewValue)
        {
            AutomationProperties.SetItemStatus(button, ControlStrings.Busy);
        }
        else
        {
            button.ClearValue(AutomationProperties.ItemStatusProperty);
        }

        UIElementAutomationPeer.FromElement(button)?.RaisePropertyChangedEvent(
            AutomationElementIdentifiers.ItemStatusProperty, before, AutomationProperties.GetItemStatus(button));
    }
}
