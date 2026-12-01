using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.Presentation.Commands;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MailDesk.Desktop.Input;

/// <summary>把展開後的命令選單項目變成 WPF 的選單項目，供選單、右鍵選單與命令列使用。</summary>
internal static class CommandMenuItems
{
    /// <summary>
    /// 不可用的命令不設為停用：停用的選單項目無法以鍵盤到達，使用者就讀不到原因。改以停用的文字色彩呈現，
    /// 原因放在工具提示與輔助技術的說明文字；點選時不執行，改為顯示原因。
    /// </summary>
    public static IEnumerable<Control> Create(IEnumerable<CommandMenuItem> items, Action<string> showUnavailableReason)
    {
        foreach (CommandMenuItem item in items)
        {
            yield return item is CommandMenuCommand command ? CreateItem(command, showUnavailableReason) : new Separator();
        }
    }

    /// <summary>圖示名稱是 Fluent System Icons 的符號名稱；名稱不存在時丟出例外，在開發時就會發現。</summary>
    public static SymbolIcon CreateIcon(string name) => new() { Symbol = Enum.Parse<SymbolRegular>(name) };

    private static MenuItem CreateItem(CommandMenuCommand command, Action<string> showUnavailableReason)
    {
        MenuItem menuItem = new()
        {
            Header = command.Title,
            InputGestureText = command.ShortcutText,
            Icon = command.Icon is null ? null : CreateIcon(command.Icon),
        };
        AutomationProperties.SetAutomationId(menuItem, command.CommandId);
        if (!command.IsAvailable)
        {
            menuItem.SetResourceReference(Control.ForegroundProperty, "TextFillColorDisabledBrush");
            menuItem.ToolTip = command.UnavailableReason;
            AutomationProperties.SetHelpText(menuItem, command.UnavailableReason);
        }

        menuItem.Click += (_, _) =>
        {
            CommandAvailability result = command.Execute();
            if (!result.IsAvailable)
            {
                showUnavailableReason(result.Reason);
            }
        };
        return menuItem;
    }
}
