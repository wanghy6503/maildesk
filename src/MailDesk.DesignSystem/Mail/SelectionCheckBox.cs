using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 郵件列的勾選方塊。勾選狀態只反映列的 <see cref="MailRow.IsSelected"/>；點擊（或輔助技術的切換）
/// 不改變自己的狀態，而是請列發出 <see cref="MailRow.SelectionToggleRequestedEvent"/>，由呼叫端的選取模型決定結果。
/// </summary>
public sealed class SelectionCheckBox : CheckBox
{
    protected override void OnToggle()
    {
        if (TemplatedParent is MailRow row)
        {
            row.RequestSelectionToggle();
        }
    }
}
