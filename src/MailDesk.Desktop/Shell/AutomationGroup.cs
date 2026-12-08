using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 讓輔助技術看得到的一組內容：以 <c>AutomationProperties.Name</c> 命名的群組，
/// 例如活動明細中的一個帳號或一列，或是助手面板中「將送出的內容」與「結果」兩個區塊。
/// 本身不能取得焦點，焦點落在其中的按鈕時螢幕閱讀程式會先讀出群組的名稱。
/// </summary>
internal sealed class AutomationGroup : ContentControl
{
    public AutomationGroup()
    {
        Focusable = false;
        IsTabStop = false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this);

    private sealed class GroupAutomationPeer(AutomationGroup owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(AutomationGroup);
    }
}
