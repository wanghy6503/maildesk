using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 閱讀窗格：沒有帳號或沒有選取時是空狀態，選取多個時是批次面板，
/// 選取一個時是原生的討論串標頭加上承載閱讀頁的網頁區。
/// </summary>
internal sealed partial class ReadingPaneView : UserControl
{
    /// <summary>標頭的動作，依序排列。</summary>
    private static readonly string[] HeaderCommands =
    [
        CommandIds.ReadingOpenInNewWindow,
        CommandIds.ReadingExpandAll,
        CommandIds.ReadingCollapseAll,
        CommandIds.ReadingOriginalColors,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.ToggleStar,
    ];

    private readonly Dictionary<Button, string> _actions = [];
    private ReadingPaneHost? _host;
    private ReadingFindViewModel? _find;
    private ReadingNoticeBinder? _activityNotice;
    private SnoozeNoticeBinder? _snoozeNotice;
    private ReminderNoticeBinder? _reminderNotice;
    private Button? _back;

    public ReadingPaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        FindBar.FocusReturned += (_, _) => Page.FocusContent();
    }

    /// <summary>尋找列開啟中而且鍵盤焦點在其中：這時的 Esc 關閉尋找列（焦點所在控制項的暫時狀態）。</summary>
    public bool HasFocusedFind => FindBar.HasFocusedFind;

    /// <summary>關閉尋找列並移除標示。</summary>
    public void CancelFind() => FindBar.Cancel();

    private ShellContext? Context => DataContext as ShellContext;

    /// <summary>區域取得焦點時的預設元素：網頁內容；沒有討論串時是這個區域本身。</summary>
    public bool FocusDefault() => Thread.Visibility == Visibility.Visible
        ? Page.FocusContent() || Focus()
        : MoveFocus(new TraversalRequest(FocusNavigationDirection.First)) || Focus();

    /// <summary>以目前的可用性更新標頭的動作。</summary>
    public void RefreshActions()
    {
        if (Context is not { } context)
        {
            return;
        }

        foreach ((Button button, string commandId) in _actions)
        {
            CommandButton.Refresh(context, button, commandId);
        }

        if (_back is not null)
        {
            CommandButton.Refresh(context, _back, CommandIds.Back);
        }

        // 批次面板的命令依選取與帳號決定可用性，跨帳號時移動與標籤說明要先選取同一個帳號的郵件
        if (Batch.Visibility == Visibility.Visible)
        {
            Batch.Commands = CommandItems.For(context, MailMenus.Batch);
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ShellContext old)
        {
            old.Reading.PropertyChanged -= OnReadingChanged;
            old.Workspace.PropertyChanged -= OnWorkspaceChanged;
        }

        if (e.NewValue is not ShellContext context)
        {
            return;
        }

        Page.Theme = context.Theme;
        if (_host is null)
        {
            _host = context.CreateReadingPane(Page);

            // 信內尋找：尋找列是結果的朗讀來源；閱讀區經由它執行尋找命令與搜尋結果的標示。查詢同時尋找原文與簡繁通用的正規化值
            _find = _host.AttachFind(FindBar, context.FindQueryValues);
            FindBar.Attach(_find);
            context.Reading.FindInThread = _find;
        }

        _back = CommandButton.Create(context, CommandIds.Back);
        Leading.Child = _back;
        context.Workspace.PropertyChanged += OnWorkspaceChanged;
        UpdateBack();

        Actions.Children.Clear();
        _actions.Clear();
        foreach (string commandId in HeaderCommands)
        {
            Button button = CommandButton.Create(context, commandId);
            _actions[button] = commandId;
            Actions.Children.Add(button);
        }

        Actions.Children.Add(CreateMessageMenuButton(context));

        _activityNotice?.Detach();
        _activityNotice = new ReadingNoticeBinder(context.Activity.ReadingNotice, ActivityNotice, PendingSync);
        _snoozeNotice?.Detach();
        _snoozeNotice = context.Snooze.Notice is { } snoozeNotice ? new SnoozeNoticeBinder(snoozeNotice, SnoozeNotice) : null;
        _reminderNotice?.Detach();
        _reminderNotice = context.Reminders.Notice is { } reminderNotice ? new ReminderNoticeBinder(reminderNotice, ReminderNotice) : null;

        context.Reading.PropertyChanged += OnReadingChanged;
        UpdateState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_find is not null)
        {
            if (Context?.Reading is { } reading && ReferenceEquals(reading.FindInThread, _find))
            {
                reading.FindInThread = null;
            }

            // 尋找本身隨閱讀頁的主機一起處置
            FindBar.Detach();
            _find = null;
        }

        _host?.Dispose();
        _host = null;
        _activityNotice?.Detach();
        _activityNotice = null;
        _snoozeNotice?.Detach();
        _snoozeNotice = null;
        _reminderNotice?.Detach();
        _reminderNotice = null;
    }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingViewModel.State) or nameof(ReadingViewModel.IsRetained) or null or "")
        {
            UpdateState();
        }

        RefreshActions();
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceContext.IsReadingViewOverList) or null or "")
        {
            UpdateBack();
        }
    }

    /// <summary>只有閱讀檢視佔據清單的位置時，才需要回到清單的按鈕；閱讀窗格與清單並列時清單就在旁邊。</summary>
    private void UpdateBack()
    {
        Leading.Visibility = Context?.Workspace.IsReadingViewOverList == true ? Visibility.Visible : Visibility.Collapsed;
        if (_back is not null && Context is { } context)
        {
            CommandButton.Refresh(context, _back, CommandIds.Back);
        }
    }

    private void UpdateState()
    {
        ReadingState state = Context?.Reading.State ?? ReadingState.Empty;
        Empty.Visibility = state == ReadingState.Empty ? Visibility.Visible : Visibility.Collapsed;
        Batch.Visibility = state == ReadingState.Batch ? Visibility.Visible : Visibility.Collapsed;
        Thread.Visibility = state == ReadingState.Thread ? Visibility.Visible : Visibility.Collapsed;
        Retained.Visibility = Context?.Reading.IsRetained == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshActions();
    }

    /// <summary>
    /// 逐封的命令（標為未讀、星號、刪除這封）：作用在閱讀區中有焦點的郵件，沒有時是最後一封顯示的郵件。
    /// 選單每次開啟時以當下的可用性展開。
    /// </summary>
    private static Button CreateMessageMenuButton(ShellContext context)
    {
        string label = ShellStrings.Table["MessageCommands"];
        Button button = CommandButton.Create("MoreVertical24", label, null);
        button.ToolTip = label;
        AutomationProperties.SetAutomationId(button, "MailDesk.ReadingPane.MessageCommands");
        button.Click += (_, _) =>
        {
            ContextMenu menu = new() { PlacementTarget = button, Placement = PlacementMode.Bottom };
            AutomationProperties.SetAutomationId(menu, "MailDesk.ReadingPane.MessageCommands.Menu");
            foreach (Control item in CommandMenuItems.Create(
                MailMenus.Message.Expand(context.Commands, context.Shortcuts.Keymap),
                context.ShowUnavailableReason))
            {
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        };
        return button;
    }
}
