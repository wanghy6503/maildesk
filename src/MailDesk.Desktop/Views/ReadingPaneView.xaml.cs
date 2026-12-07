using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Ai.Reading;
using MailDesk.Desktop.Ai.Triage;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Snooze;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Ai.Triage;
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
        CommandIds.ReadingPrintThread,
        CommandIds.ReadingSavePdf,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.ToggleStar,
        CommandIds.AiAssistantToggle,

        // 每日簡報與閱讀助手相鄰：只在使用者按下時以今天的重點彙整一次
        CommandIds.AiBriefingOpen,
    ];

    private readonly Dictionary<Button, string> _actions = [];
    private ReadingPaneHost? _host;
    private ReadingFindViewModel? _find;
    private ReadingNoticeBinder? _activityNotice;
    private SnoozeNoticeBinder? _snoozeNotice;
    private ReminderNoticeBinder? _reminderNotice;
    private Button? _back;
    private AiReadingShell? _ai;
    private AiReadingPanel? _assistant;
    private FocusTarget? _assistantReturn;
    private SmartTriageCardViewModel? _triageCard;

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

    /// <summary>AI 助手的面板（焦點區域「助手」的根元素）。</summary>
    public FrameworkElement AssistantArea => AssistantRegion;

    /// <summary>AI 助手開啟中。</summary>
    public bool IsAssistantOpen => _ai?.Panel.IsOpen == true;

    /// <summary>AI 助手開啟中而且鍵盤焦點在其中：這時的 Esc 關閉助手（結果與輸入的問題都保留）。</summary>
    public bool HasFocusedAssistant => IsAssistantOpen && AssistantRegion.IsKeyboardFocusWithin;

    /// <summary>AI 助手中有展開的下拉清單：這時的 Esc 先收起它。</summary>
    public bool HasOpenAssistantDropDown => IsAssistantOpen && _assistant?.HasOpenDropDown == true;

    /// <summary>收起 AI 助手中展開的下拉清單。</summary>
    public void CloseAssistantDropDowns() => _assistant?.CloseDropDowns();

    /// <summary>關閉 AI 助手；焦點在其中時回到開啟它的位置。</summary>
    public void CloseAssistant() => _ai?.Panel.Close();

    /// <summary>把焦點移到 AI 助手；沒有開啟時傳回 <see langword="false"/>。</summary>
    public bool FocusAssistant() => IsAssistantOpen && _assistant?.FocusFirst() == true;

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

        AttachAssistant(context);
        AttachTriageCard(context);

        context.Reading.PropertyChanged += OnReadingChanged;
        UpdateState();
    }

    /// <summary>
    /// AI 助手：面板放在網頁區右側，精簡卡片放在閱讀頁上方，閱讀頁的右鍵選單加上「AI 助手」。
    /// 面板開啟時記住焦點所在的位置並把焦點移進面板，關閉時焦點若在面板中就回到那個位置。沒有助手（以範例資料啟動）時都不顯示。
    /// </summary>
    private void AttachAssistant(ShellContext context)
    {
        DetachAssistant();
        if (context.AiReading is not { } ai)
        {
            return;
        }

        _ai = ai;
        _assistant = new AiReadingPanel { DataContext = ai.Panel };
        AssistantRegion.Child = _assistant;
        AiCard.Content = new AiReadingCard { DataContext = ai.Card };
        ai.Panel.PropertyChanged += OnAssistantChanged;
        ai.Card.PropertyChanged += OnCardChanged;
        if (_host is not null)
        {
            _host.Page.AssistantRequested = context.OpenAssistantWithSelection;
        }

        UpdateCard();
        UpdateAssistant(moveFocus: false);
    }

    private void DetachAssistant()
    {
        if (_ai is null)
        {
            return;
        }

        _ai.Panel.PropertyChanged -= OnAssistantChanged;
        _ai.Card.PropertyChanged -= OnCardChanged;
        if (_host is not null)
        {
            _host.Page.AssistantRequested = null;
        }

        AssistantRegion.Child = null;
        AiCard.Content = null;
        _assistant = null;
        _ai = null;
    }

    /// <summary>智慧整理的卡片放在閱讀頁上方、精簡卡片之前；沒有智慧整理（以範例資料啟動或沒有註冊）時不顯示。</summary>
    private void AttachTriageCard(ShellContext context)
    {
        DetachTriageCard();
        if (context.SmartTriage is not { } triage)
        {
            return;
        }

        _triageCard = triage.Card;
        TriageCard.Content = new SmartTriageCard { DataContext = triage.Card };
        triage.Card.PropertyChanged += OnTriageCardChanged;
        UpdateTriageCard();
    }

    private void DetachTriageCard()
    {
        if (_triageCard is null)
        {
            return;
        }

        _triageCard.PropertyChanged -= OnTriageCardChanged;
        TriageCard.Content = null;
        _triageCard = null;
        UpdateTriageCard();
    }

    private void OnTriageCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SmartTriageCardViewModel.IsVisible) or null or "")
        {
            UpdateTriageCard();
        }
    }

    private void UpdateTriageCard() => TriageCard.Visibility = _triageCard?.IsVisible == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnAssistantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiReadingAssistantViewModel.IsOpen))
        {
            UpdateAssistant(moveFocus: true);
        }
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiReadingCardViewModel.HasContent) or null or "")
        {
            UpdateCard();
        }
    }

    private void UpdateCard() => AiCard.Visibility = _ai?.Card.HasContent == true ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateAssistant(bool moveFocus)
    {
        FocusRegions? focus = Context?.Workspace.Focus;
        if (IsAssistantOpen)
        {
            if (AssistantRegion.Visibility == Visibility.Visible)
            {
                return;
            }

            _assistantReturn = focus?.Capture();
            AssistantRegion.Visibility = Visibility.Visible;
            focus?.SetAvailable(FocusRegion.Assistant, true);
            if (moveFocus && focus is not null)
            {
                // 面板要先排版完成才有可以取得焦點的元素
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => focus.MoveTo(FocusRegion.Assistant));
            }

            return;
        }

        bool hadFocus = AssistantRegion.IsKeyboardFocusWithin;
        AssistantRegion.Visibility = Visibility.Collapsed;
        focus?.SetAvailable(FocusRegion.Assistant, false);
        if (hadFocus && focus is not null && _assistantReturn is { } target)
        {
            focus.Restore(target);
        }

        _assistantReturn = null;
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

        DetachAssistant();
        DetachTriageCard();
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
