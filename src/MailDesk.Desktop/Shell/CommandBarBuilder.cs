using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Commands;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 由命令登錄表產生命令列：左邊是主要命令與作用於選取的命令，接著是檢視選項，最右是「更多」。
/// 按鈕只建立一次，可用性在選取、檢視或焦點改變時更新；空間不足時收起來的命令放進「更多」的選單。
/// </summary>
internal sealed class CommandBarBuilder
{
    private static readonly string[] BarCommands =
    [
        CommandIds.Compose,
        CommandIds.Sync,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.MarkRead,
        CommandIds.MarkUnread,
        CommandIds.ToggleStar,
        CommandIds.Move,
        CommandIds.Snooze,
        CommandIds.SetReminder,
    ];

    private static readonly CommandMenu ViewOptions = new(
    [
        CommandIds.ReadingPaneRight,
        CommandIds.ReadingPaneBottom,
        CommandIds.ReadingPaneOff,
        CommandMenu.Separator,
        CommandIds.ToggleFolderPane,
        CommandMenu.Separator,
        CommandIds.DensityStandard,
        CommandIds.DensityCompact,
        CommandMenu.Separator,
        CommandIds.ThemeSystem,
        CommandIds.ThemeLight,
        CommandIds.ThemeDark,
    ]);

    private readonly CommandBarPanel _panel;
    private readonly ShellContext _context;
    private readonly Dictionary<Button, string> _commandIds = [];
    private Button? _viewOptions;

    public CommandBarBuilder(CommandBarPanel panel, ShellContext context)
    {
        _panel = panel;
        _context = context;
        Build();
    }

    /// <summary>以目前的可用性更新每個按鈕。</summary>
    public void Refresh()
    {
        foreach ((Button button, string commandId) in _commandIds)
        {
            CommandButton.Refresh(_context, button, commandId);
        }
    }

    private void Build()
    {
        _panel.Children.Clear();
        _panel.Reset();
        _commandIds.Clear();

        foreach (string commandId in BarCommands)
        {
            Button button = CommandButton.Create(_context, commandId, withLabel: commandId == CommandIds.Compose);
            if (commandId == CommandIds.Compose)
            {
                button.SetResourceReference(FrameworkElement.StyleProperty, "Md.Button.Primary");
            }

            _commandIds[button] = commandId;
            _panel.Children.Add(button);
        }

        _viewOptions = CreateMenuButton("Options24", ShellStrings.Table["ViewOptions"], "MailDesk.CommandBar.ViewOptions", () => ViewOptions.Entries);
        _panel.Children.Add(_viewOptions);
        _panel.Children.Add(CreateMenuButton("MoreHorizontal24", ShellStrings.Table["MoreCommands"], "MailDesk.CommandBar.More", HiddenEntries));
    }

    /// <summary>
    /// 「更多」的內容：先是空間不足而收起來的命令（檢視選項被收起來時，它的命令也接在後面），
    /// 最後固定放命令面板與快捷鍵速查，不知道快捷鍵的人也找得到它們。
    /// </summary>
    private IReadOnlyList<string> HiddenEntries()
    {
        List<string> entries = [];
        foreach (UIElement hidden in _panel.Hidden)
        {
            if (hidden is Button button && _commandIds.TryGetValue(button, out string? commandId))
            {
                entries.Add(commandId);
            }
            else if (ReferenceEquals(hidden, _viewOptions))
            {
                if (entries.Count > 0)
                {
                    entries.Add(CommandMenu.Separator);
                }

                entries.AddRange(ViewOptions.Entries);
            }
        }

        if (entries.Count > 0)
        {
            entries.Add(CommandMenu.Separator);
        }

        entries.Add(CommandIds.CommandPalette);
        entries.Add(CommandIds.ShowShortcuts);
        return entries;
    }

    private Button CreateMenuButton(string icon, string label, string automationId, Func<IReadOnlyList<string>> entries)
    {
        Button button = CommandButton.Create(icon, label, null);
        button.ToolTip = label;
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) =>
        {
            ContextMenu menu = new() { PlacementTarget = button, Placement = PlacementMode.Bottom };
            AutomationProperties.SetAutomationId(menu, automationId + ".Menu");
            foreach (Control item in CommandMenuItems.Create(
                new CommandMenu(entries()).Expand(_context.Commands, _context.Shortcuts.Keymap),
                _context.ShowUnavailableReason))
            {
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        };
        return button;
    }
}
