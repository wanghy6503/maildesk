using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 行事曆用來排列的項目控制項（日子、格子、時刻與事件）：輔助技術看到的是其中的按鈕與文字本身，不是一份以資料物件命名的清單。
/// 有名稱時是一個群組（例如「全天的事件」「依時間排列的事件」），螢幕助讀程式可以在群組之間移動；沒有名稱時只是排版，不出現在控制項檢視中。
/// </summary>
internal sealed class CalendarItemsControl : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new LayoutPeer(this);

    private sealed class LayoutPeer(CalendarItemsControl owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(CalendarItemsControl);

        protected override bool IsControlElementCore() => !string.IsNullOrEmpty(AutomationProperties.GetName(Owner));

        protected override bool IsContentElementCore() => IsControlElementCore();
    }
}
