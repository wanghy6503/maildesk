using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.Core.Mailbox;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 閱讀窗格卡片上逐封命令的實作：可用性以那張卡片的郵件為作用對象向命令系統詢問；執行時先把那封郵件設為
/// 工作脈絡中有焦點的郵件（並確定最近的內容區域是閱讀區），再經由命令系統執行，所以快捷鍵、選單與按鈕的結果完全相同。
/// 「更多」以原生選單呈現逐封命令。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed class ReadingMessageCommands : IReadingMessageCommands
{
    private readonly CommandDispatcher _commands;
    private readonly WorkspaceContext _workspace;
    private readonly Func<Keymap> _keymap;
    private readonly Action<string> _showUnavailableReason;
    private readonly Func<FrameworkElement?> _menuTarget;

    /// <param name="commands">命令系統。</param>
    /// <param name="workspace">工作脈絡；逐封命令的作用對象由它解析。</param>
    /// <param name="keymap">目前的綁定，選單項目顯示快捷鍵用。</param>
    /// <param name="showUnavailableReason">命令不可用時說明原因。</param>
    /// <param name="menuTarget">「更多」選單出現的位置（閱讀頁所在的網頁區）；還沒有時選單出現在滑鼠的位置。</param>
    public ReadingMessageCommands(
        CommandDispatcher commands,
        WorkspaceContext workspace,
        Func<Keymap> keymap,
        Action<string> showUnavailableReason,
        Func<FrameworkElement?> menuTarget)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(keymap);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        ArgumentNullException.ThrowIfNull(menuTarget);
        _commands = commands;
        _workspace = workspace;
        _keymap = keymap;
        _showUnavailableReason = showUnavailableReason;
        _menuTarget = menuTarget;
    }

    public string? FindUnavailableReason(string commandId, ThreadId thread, MessageId message) =>
        _commands.Registry.Contains(commandId)
            ? _commands.GetAvailability(commandId, new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(thread, message)])).Reason
            : ReadingStrings.Get("CommandNotProvided");

    public void Execute(string commandId, ThreadId thread, MessageId message)
    {
        if (!_commands.Registry.Contains(commandId))
        {
            _showUnavailableReason(ReadingStrings.Get("CommandNotProvided"));
            return;
        }

        FocusMessage(message);
        CommandAvailability result = _commands.Execute(commandId);
        if (!result.IsAvailable)
        {
            _showUnavailableReason(result.Reason);
        }
    }

    public void ShowMenu(ThreadId thread, MessageId message)
    {
        FocusMessage(message);
        var definition = new CommandMenu([.. ReadingMessageCommandIds.Menu.Where(_commands.Registry.Contains)]);
        FrameworkElement? target = _menuTarget();
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = target is null || target.IsMouseOver ? PlacementMode.MousePoint : PlacementMode.Center,
        };
        AutomationProperties.SetAutomationId(menu, "MailDesk.ReadingPane.CardCommands.Menu");
        foreach (Control item in CommandMenuItems.Create(definition.Expand(_commands, _keymap()), _showUnavailableReason))
        {
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    /// <summary>
    /// 命令系統依工作脈絡解析「單一郵件」的作用對象：最近的內容區域是閱讀區而且有郵件有焦點時是那封郵件。
    /// 按下卡片上的按鈕時鍵盤焦點已在閱讀頁中，這裡再確定一次，作用對象才不會退回最後一封郵件。
    /// </summary>
    private void FocusMessage(MessageId message)
    {
        _workspace.SetFocusedMessage(message);
        if (_workspace.Focus.LastContentRegion != FocusRegion.Reading)
        {
            _workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        }
    }
}
