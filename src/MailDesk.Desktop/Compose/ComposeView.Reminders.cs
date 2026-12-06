using System.Windows.Automation;
using MailDesk.Core.Reminders;
using MailDesk.Desktop.Reminders;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Reminders;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MailDesk.Desktop.Compose;

internal sealed partial class ComposeView
{
    /// <summary>
    /// 寄送選項中的「若沒有回覆就提醒我」子選單：不提醒、1 天、2 天、3 天、1 週與自訂的日期時間（以對話框選擇）；
    /// 目前的選擇有勾選，標題附上它。選擇保存在撰寫檢視中，寄送時隨凍結記錄。
    /// </summary>
    private MenuItem ReminderMenu(ComposeViewModel compose)
    {
        ComposeReminderOption option = compose.Reminder;
        var menu = new MenuItem { Header = option.MenuHeader };
        AutomationProperties.SetAutomationId(menu, "MailDesk.Compose.Reminder");
        menu.Items.Add(Item(option.NoneLabel, option.Clear, isChecked: !option.IsSet, "MailDesk.Compose.Reminder.None"));
        foreach (ReminderChoice choice in ComposeReminderOption.Choices)
        {
            menu.Items.Add(Item(
                ComposeReminderOption.ChoiceLabel(choice),
                () => option.Choose(choice),
                isChecked: option.Choice == choice,
                "MailDesk.Compose.Reminder." + choice));
        }

        menu.Items.Add(Item(
            option.CustomLabel,
            () => option.CreatePicker(new ReminderPickerDialog()).Open(option.Set),
            isChecked: option.IsCustom,
            "MailDesk.Compose.Reminder.Custom"));
        return menu;
    }
}
