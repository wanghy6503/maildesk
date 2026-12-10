using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Overlays;
using MailDesk.Desktop.Accounts;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.CommandPalette;
using MailDesk.Desktop.Compose;
using MailDesk.Desktop.Folders;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Search;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.ShortcutHelp;
using MailDesk.Desktop.Snooze;
using MailDesk.Desktop.Tray;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Workspace;
using Wpf.Ui.Controls;
using Notification = MailDesk.Presentation.Feedback.Notification;
using SearchChip = MailDesk.Presentation.Search.SearchChip;
using Toast = MailDesk.Presentation.Feedback.Toast;

namespace MailDesk.Desktop;

/// <summary>
/// 主視窗：把各區域放進版面、把焦點與按鍵接到命令系統，並把回饋服務接到設計系統的元件。
/// </summary>
public partial class MainWindow : FluentWindow, IAnnouncer, IOverlayPresenter, IConfirmationPresenter, IEscapeContext
{
    // 分隔線停下來之後才把尺寸寫回偏好：拖曳時每一個像素都寫入設定會變成大量的檔案寫入
    private static readonly TimeSpan SplitterCommitDelay = TimeSpan.FromMilliseconds(300);

    // 內嵌撰寫區的高度：預設、最小，以及閱讀區上方的討論串至少保留的高度
    private const double InlineComposeDefaultHeight = 360;
    private const double InlineComposeMinHeight = 240;
    private const double ReadingAboveComposeMinHeight = 120;

    private readonly List<(FrameworkElement Element, FocusRegion Region)> _regions = [];
    private readonly DispatcherTimer _splitterCommit;
    private ShellContext? _context;
    private CommandBarBuilder? _commandBar;
    private OverlayViewModel? _overlay;
    private Countdown? _shownCountdown;
    private FocusTarget? _overlayReturn;
    private IDisposable? _overlayCoverage;
    private bool _applyingLayout;
    private bool _placementRestored;
    private bool _composeClosed;
    private double? _inlineComposeHeightBeforeExpand;

    // 標題列上的搜尋欄與需要處理的數量可以點選；子類別程序的委派由這個物件持有，所以留到視窗結束
    private readonly TitleBarClickableArea _titleBarClickable;

    public MainWindow()
    {
        InitializeComponent();
        _titleBarClickable = new TitleBarClickableArea(this, Search, Attention);

        // 快速設定的「所有設定」開啟設定中心；飛出視窗先收起
        Settings.AllSettingsRequested += (_, _) => SettingsFlyout.IsOpen = false;
        _splitterCommit = new DispatcherTimer { Interval = SplitterCommitDelay };
        _splitterCommit.Tick += (_, _) =>
        {
            _splitterCommit.Stop();
            CommitSplitters();
        };
    }

    /// <summary>把外殼接上視窗；啟動時呼叫一次。</summary>
    internal void Attach(ShellContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        DataContext = context;

        _regions.AddRange(
        [
            (Search, FocusRegion.TitleSearch),
            (CommandBarRegion, FocusRegion.CommandBar),
            (NavRail, FocusRegion.Navigation),
            (FolderPane, FocusRegion.Navigation),
            (FloatingFolders, FocusRegion.Navigation),
            (ListPane, FocusRegion.List),
            (OutboxPane, FocusRegion.List),
            (ContactsPane, FocusRegion.List),
            (AssistantPane, FocusRegion.List),

            // 行事曆的左側窗格算在導覽、詳情算在閱讀，要先於整個行事曆比對
            (CalendarPane.SidebarArea, FocusRegion.Navigation),
            (CalendarPane.DetailsArea, FocusRegion.Reading),
            (CalendarPane, FocusRegion.List),

            // 閱讀助手的面板在閱讀窗格之中，要先於閱讀區比對
            (ReadingPane.AssistantArea, FocusRegion.Assistant),
            (ReadingPane, FocusRegion.Reading),
            (InlineCompose, FocusRegion.Reading),
            (StatusBar, FocusRegion.StatusBar),
        ]);

        // 聯絡人的三欄各是一個區域：通訊錄與群組是導覽、詳情是閱讀（清單沿用上面的聯絡人窗格），要先於整個窗格比對
        _regions.InsertRange(0, [(ContactsPane.SourcesArea, FocusRegion.Navigation), (ContactsPane.DetailPane, FocusRegion.Reading)]);

        _commandBar = new CommandBarBuilder(CommandBar, context);
        CommandBar.OverflowChanged += (_, _) => _commandBar.Refresh();

        EscapeHandling.Bind(context.Commands.Registry, new ComposeEscapeContext(this, context.Compose));
        ShortcutRouter.Attach(this, context.Resolver, () => HasModalOverlay, context.ShowUnavailableReason);
        ShortcutRouter.Attach(ReadingPane.Page, context.Resolver, () => HasModalOverlay, context.ShowUnavailableReason);

        AttachFeedback(context);
        AttachSearch(context);
        AttachSplitters(context);
        AttachFocus(context);
        AttachInlineCompose(context);

        context.Shell.PropertyChanged += (_, _) => ApplyLayout();

        // 選取、檢視、最近的內容區域、復原堆疊與帳號改變時，命令列與閱讀窗格標頭的可用性跟著更新
        context.CommandAvailabilityChanged += (_, _) =>
        {
            _commandBar.Refresh();
            ReadingPane.RefreshActions();
        };
        context.Workspace.PropertyChanged += OnWorkspaceChanged;
        if (context.Calendar is { } calendar)
        {
            // 行事曆右側的詳情或編輯器開啟或關閉時，閱讀區域是否在區域的循環中跟著改變
            calendar.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(CalendarViewModel.IsSidePaneOpen) or nameof(CalendarViewModel.Details) or nameof(CalendarViewModel.Editor))
                {
                    ApplyLayout();
                }
            };
        }

        // 從浮動的資料夾面板切換檢視之後把面板收起來，使用者才看得到結果
        context.Workspace.ViewChanged += (_, _) => FolderFlyout.IsOpen = false;
        Panes.SizeChanged += (_, _) => UpdateContentSize();

        context.Start();
        ApplyLayout();
        _commandBar.Refresh();
        RefreshDescribe();
    }

    private ShellContext Context => _context ?? throw new InvalidOperationException("The shell is not attached yet.");

    /// <inheritdoc/>
    public void Announce(string text) => FeedbackAnnouncer.Announce(this, text);

    /// <inheritdoc/>
    public void Show(OverlayViewModel overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        _ = ShowOverlayAsync(overlay);
    }

    /// <inheritdoc/>
    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    /// <inheritdoc/>
    public bool HasOpenPopup => Search.IsSuggestionListOpen || SettingsFlyout.IsOpen || AttentionFlyout.IsOpen || StatusBar.IsActivityPanelOpen || ReadingPane.HasOpenAssistantDropDown;

    /// <inheritdoc/>
    public bool HasModalOverlay => Dialogs.IsOpen || _overlay is not null;

    /// <inheritdoc/>
    public SearchBoxState SearchBox => !Search.IsKeyboardFocusWithin ? SearchBoxState.NotFocused
        : Search.HasText ? SearchBoxState.FocusedWithText
        : SearchBoxState.FocusedEmpty;

    /// <inheritdoc/>
    public bool FocusedControlHasTransientState => ReadingPane.HasFocusedFind || ReadingPane.HasFocusedAssistant || IsCalendarSidePaneOpen;

    /// <summary>行事曆顯示中而且右側開著詳情或編輯器：Esc 先交給它們。</summary>
    private bool IsCalendarSidePaneOpen => Context.Workspace.IsCalendarShown && Context.Calendar is { IsSidePaneOpen: true };

    /// <inheritdoc/>
    public int SelectionCount => Context.Workspace.IsListReplaced ? 0 : Context.Workspace.SelectionCount;

    /// <inheritdoc/>
    public bool IsSearchResult => !Context.Workspace.IsListReplaced && Context.Workspace.CurrentView.IsSearch;

    /// <inheritdoc/>
    public bool IsReadingViewInListPosition => Context.Workspace.IsReadingViewOverList;

    /// <inheritdoc/>
    public void CloseTopmostPopup()
    {
        // 搜尋欄的建議清單在焦點所在的搜尋欄下方，是最上層的彈出層
        if (Search.IsSuggestionListOpen)
        {
            Search.IsSuggestionListOpen = false;
            Context.Search.Bar.DismissSuggestions();
            return;
        }

        if (SettingsFlyout.IsOpen)
        {
            SettingsFlyout.IsOpen = false;
            return;
        }

        if (AttentionFlyout.IsOpen)
        {
            AttentionFlyout.IsOpen = false;
            return;
        }

        if (ReadingPane.HasOpenAssistantDropDown)
        {
            ReadingPane.CloseAssistantDropDowns();
            return;
        }

        StatusBar.IsActivityPanelOpen = false;
    }

    /// <inheritdoc/>
    public void CancelModalOverlay()
    {
        if (Dialogs.IsOpen)
        {
            Dialogs.Cancel();
            return;
        }

        _overlay?.Close();
    }

    /// <inheritdoc/>
    public void ClearSearchText() => Search.Clear();

    /// <inheritdoc/>
    public void ReturnFocusToContentRegion() => Context.Workspace.Focus.MoveToLastContentRegion();

    /// <inheritdoc/>
    public void CancelTransientState()
    {
        // 行事曆的編輯器：交給編輯器（依序關閉它的彈出內容，最後關閉編輯器；關閉時行事曆的檢視把焦點送回選取的事件）
        if (IsCalendarSidePaneOpen && Context.Calendar!.IsEditorOpen)
        {
            Context.Calendar.HandleEscape();
            return;
        }

        // 行事曆的詳情：關閉，焦點在詳情中時回到選取的事件
        if (IsCalendarSidePaneOpen)
        {
            bool hadFocus = CalendarPane.DetailsArea.IsKeyboardFocusWithin;
            Context.Calendar!.CloseDetails();
            if (hadFocus)
            {
                CalendarPane.FocusDefault();
            }

            return;
        }

        // 焦點在尋找列時關閉尋找列；在助手中時關閉助手（焦點回到開啟它的位置，結果與輸入的問題都保留）
        if (ReadingPane.HasFocusedFind)
        {
            ReadingPane.CancelFind();
            return;
        }

        ReadingPane.CloseAssistant();
    }

    /// <inheritdoc/>
    public void CollapseSelection() => Context.Workspace.CollapseSelection();

    /// <inheritdoc/>
    public void LeaveSearch() => Context.Workspace.Search(string.Empty);

    /// <inheritdoc/>
    public void ReturnToList() => Context.Workspace.GoBack();

    /// <summary>還原視窗位置；視窗的來源建立之後、顯示之前。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_context is { } context && !_placementRestored)
        {
            _placementRestored = true;
            WindowPlacementStore.Restore(this, context.Settings);
        }
    }

    /// <summary>
    /// 關閉主視窗時的行為與結束流程，由系統匣在啟動時接上。沒有接上時關閉主視窗就結束應用程式。
    /// </summary>
    internal IMainWindowExit? Exit { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 縮到系統匣：取消這次關閉，保存位置之後隱藏視窗。外殼不釋放，同步、寄送、排程與通知照常
        if (_context is { } hiding && Exit is { MinimisesToTray: true } tray)
        {
            e.Cancel = true;
            WindowPlacementStore.Save(this, hiding.Settings);
            Hide();
            tray.MinimisedToTray();
            return;
        }

        // 開著的撰寫檢視要先保存並關閉（未修改的草稿被刪除）；保存是非同步的，所以先取消這次關閉，完成後再關閉一次
        if (_context is { } compose && !_composeClosed && compose.Compose.Launcher.Open.Count > 0)
        {
            e.Cancel = true;
            _ = CloseComposeThenWindowAsync(compose);
            return;
        }

        if (_context is { } context)
        {
            WindowPlacementStore.Save(this, context.Settings);
            context.Dispose();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// 主視窗真的關閉了（不是縮到系統匣）：走共同的結束流程。應用程式的關閉模式是「明確結束」，
    /// 沒有這一步訊息迴圈不會停止。
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (Exit is { } exit)
        {
            exit.MainWindowClosed();
        }
        else
        {
            Application.Current?.Shutdown();
        }
    }

    private async Task CloseComposeThenWindowAsync(ShellContext context)
    {
        if (_composeClosed)
        {
            return;
        }

        _composeClosed = true;
        await context.Compose.CloseAllAsync();

        // 不在這次關閉的處理之中再次關閉：排到之後
        _ = Dispatcher.BeginInvoke(Close);
    }

    /// <summary>閱讀區下方的內嵌撰寫區：撰寫介面放入或移除撰寫檢視時顯示或收起它與它的分隔線。</summary>
    private void AttachInlineCompose(ShellContext context)
    {
        InlineComposeSplitter.Minimum = InlineComposeMinHeight;
        InlineComposeSplitter.DefaultValue = InlineComposeDefaultHeight;
        InlineComposeSplitter.Value = InlineComposeDefaultHeight;
        InlineComposeSplitter.SmallChange = LayoutTokens.Get("Md.Layout.SplitterKeyboardStep");
        InlineComposeSplitter.ValueChanged += (_, _) =>
        {
            if (InlineCompose.Visibility == Visibility.Visible)
            {
                InlineComposeRow.Height = new GridLength(InlineComposeSplitter.Value);
            }
        };
        ReadingArea.SizeChanged += (_, _) =>
            InlineComposeSplitter.Maximum = Math.Max(InlineComposeMinHeight, ReadingArea.ActualHeight - ReadingAboveComposeMinHeight);
        context.Compose.AttachInline(InlineCompose, ShowInlineCompose, ExpandInlineCompose, () => HasModalOverlay);
    }

    /// <summary>
    /// 內嵌撰寫區的 AI 撰寫助手開啟時，撰寫區放大到分隔線允許的最大高度（上方的討論串只留最小高度）；
    /// 關閉時恢復放大之前的高度。放大期間使用者拖曳分隔線也一樣在關閉時恢復。
    /// </summary>
    private void ExpandInlineCompose(bool expand)
    {
        if (expand)
        {
            _inlineComposeHeightBeforeExpand ??= InlineComposeSplitter.Value;
            InlineComposeSplitter.Value = Math.Max(InlineComposeMinHeight, ReadingArea.ActualHeight - ReadingAboveComposeMinHeight);
        }
        else if (_inlineComposeHeightBeforeExpand is { } previous)
        {
            _inlineComposeHeightBeforeExpand = null;
            InlineComposeSplitter.Value = previous;
        }
    }

    private void ShowInlineCompose(bool show)
    {
        Visibility visibility = show ? Visibility.Visible : Visibility.Collapsed;
        InlineCompose.Visibility = visibility;
        InlineComposeSplitter.Visibility = visibility;
        InlineComposeSplitterRow.Height = show ? GridLength.Auto : new GridLength(0);
        InlineComposeRow.Height = show ? new GridLength(InlineComposeSplitter.Value) : new GridLength(0);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Settings.Refresh();
        SettingsFlyout.IsOpen = !SettingsFlyout.IsOpen;
    }

    /// <summary>
    /// 資料夾窗格顯示在版面中時，導覽軌的工作區按鈕只是把焦點帶過去；
    /// 窗格因為視窗太窄而收起來時，改以浮動面板開啟同一份內容。
    /// </summary>
    private void OnMailWorkspaceClick(object sender, RoutedEventArgs e)
    {
        // 聯絡人與助手是另外的工作區：按下郵件時先回到清單（目前的檢視與選取都保留著）
        if (Context.Workspace.IsContactsShown || Context.Workspace.IsAssistantShown || Context.Workspace.IsCalendarShown)
        {
            Context.Workspace.NavigateTo(Context.Workspace.CurrentView);
        }

        if (Context.Shell.IsFolderPaneVisible)
        {
            Context.Workspace.Focus.MoveTo(FocusRegion.Navigation);
            return;
        }

        FolderFlyout.IsOpen = !FolderFlyout.IsOpen;
    }

    /// <summary>導覽軌的聯絡人：以聯絡人取代清單與閱讀區。</summary>
    private void OnContactsWorkspaceClick(object sender, RoutedEventArgs e) => Context.Contacts?.Open();

    /// <summary>導覽軌的行事曆：以行事曆取代清單與閱讀區。</summary>
    private void OnCalendarWorkspaceClick(object sender, RoutedEventArgs e) => Context.Calendar?.Open();

    /// <summary>導覽軌的助手：以「詢問信箱」取代清單與閱讀區。</summary>
    private void OnAssistantWorkspaceClick(object sender, RoutedEventArgs e) => Context.AskMailbox?.Open();

    private async Task ShowOverlayAsync(OverlayViewModel overlay)
    {
        UserControl view = overlay switch
        {
            CommandPaletteViewModel => new CommandPaletteView(),
            ShortcutHelpViewModel => new ShortcutHelpView(),
            AccountWizardViewModel => new AccountWizardView(),
            MovePickerViewModel => new MovePickerView(),
            LabelPickerViewModel => new LabelPickerView(),
            FolderNameViewModel => new FolderNameView(),
            FolderRoleViewModel => new FolderRoleView(),
            SavedSearchNameViewModel => new SavedSearchNameView(),
            SearchDescribeViewModel => new SearchDescribeView(),
            SnoozePickerViewModel => new SnoozePickerView(),
            ReminderPickerViewModel => new ReminderPickerView(),
            _ => throw new NotSupportedException($"No view is registered for {overlay.GetType().Name}."),
        };

        _overlay = overlay;
        _overlayReturn = Context.Workspace.Focus.Capture();
        view.DataContext = overlay;
        overlay.PropertyChanged += OnOverlayChanged;

        // 遮罩整個視窗之前先把網頁區換成靜態畫面，否則瀏覽器的子視窗會蓋在覆蓋介面上面
        _overlayCoverage = await OverlayCoordinator.For(this).CoverAsync();
        if (!overlay.IsOpen)
        {
            CloseOverlay(overlay);
            return;
        }

        Overlays.Children.Add(view);
        Overlays.Visibility = Visibility.Visible;
    }

    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is OverlayViewModel { IsOpen: false } overlay)
        {
            CloseOverlay(overlay);
        }
    }

    private void CloseOverlay(OverlayViewModel overlay)
    {
        overlay.PropertyChanged -= OnOverlayChanged;
        Overlays.Children.Clear();
        Overlays.Visibility = Visibility.Collapsed;
        _overlayCoverage?.Dispose();
        _overlayCoverage = null;
        _overlay = null;

        if (_overlayReturn is { } target)
        {
            _overlayReturn = null;
            Context.Workspace.Focus.Restore(target);
        }
    }

    private void AttachFeedback(ShellContext context)
    {
        context.Notifications.PropertyChanged += (_, _) => UpdateNotifications();
        Notifications.ActionInvoked += (_, e) => _ = context.Notifications.InvokeActionAsync(e.Item.Id, e.ActionIndex);
        Notifications.DismissRequested += (_, e) => context.Notifications.Dismiss(e.Item.Id);
        UpdateNotifications();

        context.Toasts.PropertyChanged += (_, _) => UpdateToast();
        Toast.ActionClick += (_, _) =>
        {
            // 倒數通知的動作是「立即執行」，其他通知的動作由服務執行
            if (context.Toasts.CurrentCountdown is { } countdown)
            {
                countdown.RunNow();
                return;
            }

            _ = context.Toasts.InvokeActionAsync();
        };
        Toast.CancelClick += (_, _) => context.Toasts.CurrentCountdown?.Cancel();
        Toast.CloseClick += (_, _) => context.Toasts.Dismiss();
        Toasts.InteractionChanged += (_, _) =>
        {
            if (Toasts.IsInteracting)
            {
                context.Toasts.Pause();
            }
            else
            {
                context.Toasts.Resume();
            }
        };
        UpdateToast();

        context.Status.PropertyChanged += (_, _) => UpdateStatus();
        UpdateStatus();

        // 活動面板中工作清單之後是等待送出與失敗的變更；標題列的需要處理打開同一個面板
        StatusBar.ActivityPanelDetails = new ActivityDetailsView { DataContext = context.Activity.ViewModel };
        StatusBar.SetBinding(
            ShellStatusBar.IsActivityPanelOpenProperty,
            new System.Windows.Data.Binding(nameof(context.Activity.ViewModel.IsOpen)) { Source = context.Activity.ViewModel, Mode = System.Windows.Data.BindingMode.TwoWay });

        // 標題列的需要處理數量開啟需要處理中心；只登記了鍵、沒有前往動作的項目打開活動明細
        context.Attention.DefaultAction = context.Activity.ViewModel.Open;
        var center = new AttentionCenterViewModel(context.Attention, TimeProvider.System);
        AttentionFlyout.DataContext = center;

        // 飛出視窗與中心的開啟狀態互相同步。點擊數量本身關閉飛出視窗時，同一次點擊的開啟會被飛出視窗拒絕；
        // 這時把被拒絕的結果寫回中心，兩者才不會不一致（之後的點擊與命令才有作用）
        DependencyProperty isOpen = MailDesk.DesignSystem.Controls.Flyout.IsOpenProperty;
        DependencyPropertyDescriptor.FromProperty(isOpen, typeof(MailDesk.DesignSystem.Controls.Flyout))
            .AddValueChanged(AttentionFlyout, (_, _) => center.IsOpen = AttentionFlyout.IsOpen);
        center.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AttentionCenterViewModel.IsOpen) && AttentionFlyout.IsOpen != center.IsOpen)
            {
                AttentionFlyout.SetCurrentValue(isOpen, center.IsOpen);
                center.IsOpen = AttentionFlyout.IsOpen;
            }
        };
        Attention.Click += (_, _) => center.IsOpen = !AttentionFlyout.IsOpen;
        center.BindCommand(context.Commands.Registry);
    }

    private void UpdateNotifications()
    {
        NotificationBarService service = Context.Notifications;
        Notifications.ItemsSource = service.VisibleItems.Select(ToBarItem).ToArray();
        Notifications.IsExpanded = service.IsExpanded;
        Notifications.Visibility = service.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static NotificationBarItem ToBarItem(Notification notification) => new()
    {
        Id = notification.Id,
        Kind = notification.Severity switch
        {
            NotificationSeverity.Success => NotificationKind.Success,
            NotificationSeverity.Warning => NotificationKind.Warning,
            NotificationSeverity.Error => NotificationKind.Error,
            _ => NotificationKind.Info,
        },
        Title = notification.Title,
        Message = notification.Message,
        PrimaryActionText = notification.Actions.Count > 0 ? notification.Actions[0].Label : null,
        SecondaryActionText = notification.Actions.Count > 1 ? notification.Actions[1].Label : null,
        IsDismissible = notification.IsDismissible,
    };

    private void UpdateToast()
    {
        ToastService service = Context.Toasts;

        // 倒數的剩餘秒數在倒數物件上改變，不經過服務的屬性
        if (!ReferenceEquals(_shownCountdown, service.CurrentCountdown))
        {
            if (_shownCountdown is not null)
            {
                _shownCountdown.PropertyChanged -= OnCountdownChanged;
            }

            _shownCountdown = service.CurrentCountdown;
            if (_shownCountdown is not null)
            {
                _shownCountdown.PropertyChanged += OnCountdownChanged;
            }
        }

        if (service.CurrentCountdown is { } countdown)
        {
            Toast.Message = countdown.Message;
            Toast.ActionText = countdown.RunNowLabel;
            Toast.CancelText = countdown.CancelLabel;
            Toast.Detail = countdown.RemainingText;
            Toast.Progress = countdown.Progress;
            Toast.IsCountdown = true;
            Toasts.IsOpen = true;
            return;
        }

        if (service.CurrentToast is { } toast)
        {
            Toast.Message = toast.Message;
            Toast.ActionText = toast.Action?.Label;
            Toast.CancelText = null;
            Toast.Detail = null;
            Toast.IsCountdown = false;
            Toasts.IsOpen = true;
            return;
        }

        Toasts.IsOpen = false;
    }

    private void OnCountdownChanged(object? sender, PropertyChangedEventArgs e) => UpdateToast();

    private void UpdateStatus()
    {
        StatusBarService service = Context.Status;
        StatusBar.Activities = service.Activities;
        StatusBar.Indicator = service.Kind switch
        {
            StatusKind.Busy => StatusIndicator.Busy,
            StatusKind.Attention => StatusIndicator.Attention,
            _ => StatusIndicator.None,
        };
    }

    /// <summary>
    /// 搜尋欄與它的 ViewModel：使用者的輸入、組字狀態、送出、採用建議與移除 chip 交給 ViewModel；
    /// ViewModel 的文字、chip 與建議放回搜尋欄。取得焦點時要求建議（空白時是最近的搜尋與運算子提示）。
    /// 「以描述搜尋」的按鈕經由命令系統執行，不可用的原因隨命令的可用性更新。
    /// </summary>
    private void AttachSearch(ShellContext context)
    {
        SearchBarViewModel bar = context.Search.Bar;
        Search.QueryChanged += (_, _) => bar.Text = Search.Text;
        Search.QuerySubmitted += (_, _) => bar.Submit();
        Search.SuggestionChosen += (_, e) =>
        {
            if (e.Item is SearchSuggestion suggestion)
            {
                bar.Choose(suggestion);
            }
        };
        Search.ScopeRemoveRequested += (_, e) => RemoveChip(bar, e.Item);
        Search.ConditionRemoveRequested += (_, e) => RemoveChip(bar, e.Item);
        DependencyPropertyDescriptor.FromProperty(MailSearchBox.IsComposingProperty, typeof(MailSearchBox))
            .AddValueChanged(Search, (_, _) => bar.IsComposing = Search.IsComposing);
        Search.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                bar.RequestSuggestions();
            }
            else
            {
                bar.DismissSuggestions();
            }
        };

        bar.PropertyChanged += (_, e) => ShowSearchBar(bar, e.PropertyName);
        ShowSearchBar(bar, null);

        // 命令在外殼開始之後才綁定執行者：不可用的原因在開始之後與每次可用性改變時取得
        if (context.Search.Describe is not null)
        {
            Search.DescribeLabel = context.Commands.Registry.Get(CommandIds.SearchDescribe).Title;
            Search.DescribeRequested += (_, _) => context.Execute(CommandIds.SearchDescribe);
            context.CommandAvailabilityChanged += (_, _) => RefreshDescribe();
        }

        static void RemoveChip(SearchBarViewModel bar, object item)
        {
            if (item is SearchChipItem { Tag: SearchChip chip })
            {
                bar.Remove(chip);
            }
        }
    }

    /// <summary>「以描述搜尋」按鈕的不可用原因（例如尚未設定 AI）；沒有這個功能時不做任何事。</summary>
    private void RefreshDescribe()
    {
        if (Context.Search.Describe is not null)
        {
            Search.DescribeUnavailableReason = Context.Commands.GetAvailability(CommandIds.SearchDescribe).Reason;
        }
    }

    private void ShowSearchBar(SearchBarViewModel bar, string? property)
    {
        bool all = string.IsNullOrEmpty(property);
        if ((all || property == nameof(SearchBarViewModel.Text)) && Search.Text != bar.Text)
        {
            Search.Text = bar.Text;
        }

        if (all || property == nameof(SearchBarViewModel.ScopeChips))
        {
            Search.Scopes = bar.ScopeChips.Select(ToChipItem).ToArray();
        }

        if (all || property == nameof(SearchBarViewModel.ConditionChips))
        {
            Search.Conditions = bar.ConditionChips.Select(ToChipItem).ToArray();
        }

        if (all || property == nameof(SearchBarViewModel.Suggestions))
        {
            Search.Suggestions = bar.Suggestions;
            if (bar.Suggestions.Count == 0)
            {
                Search.IsSuggestionListOpen = false;
            }
        }

        static SearchChipItem ToChipItem(SearchChip chip) => new()
        {
            Label = chip.Label,
            IsRemovable = chip.IsRemovable,
            Problem = chip.Problem,
            RemoveName = chip.RemoveName,
            Tag = chip,
        };
    }

    private void AttachSplitters(ShellContext context)
    {
        PaneLimits limits = context.Shell.Limits;
        double step = LayoutTokens.Get("Md.Layout.SplitterKeyboardStep");
        Configure(FolderSplitter, limits.FolderMinWidth, limits.FolderMaxWidth, limits.FolderDefaultWidth);
        Configure(ListSplitter, limits.ListMinWidth, limits.ListMaxWidth, limits.ListDefaultWidth);
        Configure(ReadingSplitter, limits.ReadingMinHeight, limits.ReadingMinHeight, limits.ReadingMinHeight);

        FolderSplitter.ValueChanged += (_, _) => OnSplitterChanged(() => FolderColumn.Width = new GridLength(FolderSplitter.Value));
        ListSplitter.ValueChanged += (_, _) => OnSplitterChanged(() => ListColumn.Width = new GridLength(ListSplitter.Value));
        ReadingSplitter.ValueChanged += (_, _) => OnSplitterChanged(() => ReadingRow.Height = new GridLength(ReadingSplitter.Value));

        void Configure(PaneSplitter splitter, double minimum, double maximum, double standard)
        {
            splitter.Minimum = minimum;
            splitter.Maximum = maximum;
            splitter.DefaultValue = standard;
            splitter.SmallChange = step;
        }
    }

    private void OnSplitterChanged(Action apply)
    {
        if (_applyingLayout)
        {
            return;
        }

        apply();
        _splitterCommit.Stop();
        _splitterCommit.Start();
    }

    private void CommitSplitters()
    {
        ShellViewModel shell = Context.Shell;
        shell.FolderPaneWidth = FolderSplitter.Value;
        shell.ListPaneWidth = ListSplitter.Value;
        if (shell.EffectiveReadingPane == ReadingPanePosition.Bottom)
        {
            shell.ReadingPaneHeight = ReadingSplitter.Value;
        }
    }

    private void AttachFocus(ShellContext context)
    {
        context.Workspace.Focus.FocusRequested += (_, target) => MoveFocus(target);
        AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);
    }

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not DependencyObject focused || _context is not { } context)
        {
            return;
        }

        // 短暫通知在彈出層中，視覺樹上不在視窗底下；焦點在其中時算在狀態列區域，區域循環才會從它繼續往下走
        if (Toasts.IsKeyboardFocusWithin)
        {
            context.Workspace.Focus.NotifyFocused(FocusRegion.StatusBar, null);
            return;
        }

        foreach ((FrameworkElement element, FocusRegion region) in _regions)
        {
            if (IsAncestorOf(element, focused))
            {
                context.Workspace.Focus.NotifyFocused(region, e.NewFocus);
                return;
            }
        }
    }

    private static bool IsAncestorOf(DependencyObject ancestor, DependencyObject? node)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }

            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }

    private void MoveFocus(FocusTarget target)
    {
        // 有短暫通知（例如送出前的倒數）時，狀態列區域先停在通知的按鈕上：否則通知只能以滑鼠操作
        if (target.Region == FocusRegion.StatusBar && Toasts.FocusContent())
        {
            return;
        }

        // 聯絡人顯示時，導覽、清單與閱讀區域是聯絡人的三欄（資料夾窗格仍可以用滑鼠或 Tab 到達）
        if (Context.Workspace.IsContactsShown && ContactsPane.IsVisible && ContactsPane.MoveFocusTo(target))
        {
            return;
        }

        if (target.Element is UIElement { IsVisible: true } element && element.Focus())
        {
            return;
        }

        bool moved = target.Region switch
        {
            FocusRegion.TitleSearch => Search.Focus(),
            FocusRegion.CommandBar => CommandBarRegion.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)),
            FocusRegion.Navigation => IsCalendarLayout ? CalendarPane.FocusSidebar()
                : FolderPane.IsVisible ? FolderPane.FocusDefault() : MailWorkspaceButton.Focus(),
            FocusRegion.List => IsCalendarLayout ? CalendarPane.FocusDefault()
                : Context.Workspace.IsAssistantShown ? AssistantPane.FocusDefault()
                : Context.Workspace.IsContactsShown ? ContactsPane.FocusDefault()
                : Context.Workspace.IsOutboxShown ? OutboxPane.FocusDefault()
                : ListPane.FocusDefault(),
            FocusRegion.Reading => IsCalendarLayout ? CalendarPane.FocusDetails() : ReadingPane.FocusDefault(),
            FocusRegion.Assistant => ReadingPane.FocusAssistant(),
            FocusRegion.StatusBar => StatusBar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)),
            _ => false,
        };

        if (!moved)
        {
            Focus();
        }
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 從浮動的資料夾面板開啟待寄匣（或開啟聯絡人、助手）之後同樣把面板收起來
        if (e.PropertyName is nameof(WorkspaceContext.IsOutboxShown) or nameof(WorkspaceContext.IsContactsShown) or nameof(WorkspaceContext.IsAssistantShown)
            or nameof(WorkspaceContext.IsCalendarShown))
        {
            FolderFlyout.IsOpen = false;
        }

        if (e.PropertyName is nameof(WorkspaceContext.IsReadingViewOverList) or nameof(WorkspaceContext.IsSingleColumnLayout)
            or nameof(WorkspaceContext.IsOutboxShown) or nameof(WorkspaceContext.IsContactsShown) or nameof(WorkspaceContext.IsAssistantShown)
            or nameof(WorkspaceContext.IsCalendarShown) or null or "")
        {
            ApplyLayout();
        }
    }

    /// <summary>行事曆取代了清單、閱讀區與資料夾窗格。</summary>
    private bool IsCalendarLayout => _context is { } context && context.Workspace.IsCalendarShown && context.Calendar is not null;

    private void UpdateContentSize()
    {
        Context.Shell.ContentWidth = Panes.ActualWidth;
        Context.Shell.ContentHeight = Panes.ActualHeight;
    }

    /// <summary>
    /// 把生效的版面套到格線上。閱讀窗格換位置時只改變它在格線中的位置，不重新建立，
    /// 網頁區的瀏覽器因此不會重新載入。
    /// </summary>
    private void ApplyLayout()
    {
        if (_context is not { } context)
        {
            return;
        }

        _applyingLayout = true;
        try
        {
            ShellViewModel shell = context.Shell;

            // 行事曆佔用資料夾窗格的位置（它有自己的左側窗格）；資料夾窗格的偏好不變，回到郵件時照原樣出現
            bool calendar = IsCalendarLayout;
            bool folderVisible = shell.IsFolderPaneVisible && !calendar;
            FolderPane.Visibility = folderVisible ? Visibility.Visible : Visibility.Collapsed;
            FolderSplitter.Visibility = folderVisible ? Visibility.Visible : Visibility.Collapsed;
            FolderColumn.Width = folderVisible ? new GridLength(shell.FolderPaneWidth) : new GridLength(0);
            FolderSplitter.Value = shell.FolderPaneWidth;
            if (folderVisible)
            {
                FolderFlyout.IsOpen = false;
            }

            bool readingOverList = context.Workspace.IsReadingViewOverList;
            ReadingPanePosition position = readingOverList ? ReadingPanePosition.Right : shell.EffectiveReadingPane;
            bool bottom = !readingOverList && position == ReadingPanePosition.Bottom;
            bool side = !readingOverList && position == ReadingPanePosition.Right;

            ListPane.Visibility = readingOverList ? Visibility.Collapsed : Visibility.Visible;
            ReadingPane.Visibility = readingOverList || position != ReadingPanePosition.Off ? Visibility.Visible : Visibility.Collapsed;
            ReadingArea.Visibility = ReadingPane.Visibility;
            ListSplitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
            ReadingSplitter.Visibility = bottom ? Visibility.Visible : Visibility.Collapsed;

            Grid.SetRow(ReadingArea, bottom ? 2 : 0);
            Grid.SetColumn(ReadingArea, side ? 2 : 0);
            Grid.SetColumnSpan(ReadingArea, side ? 1 : 3);

            ListColumn.Width = side ? new GridLength(shell.ListPaneWidth) : new GridLength(1, GridUnitType.Star);
            ReadingSplitterColumn.Width = side ? GridLength.Auto : new GridLength(0);
            ReadingColumn.Width = side ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            ReadingSplitterRow.Height = bottom ? GridLength.Auto : new GridLength(0);
            ReadingRow.Height = bottom ? new GridLength(shell.ReadingPaneHeight) : new GridLength(0);

            ListSplitter.Value = shell.ListPaneWidth;
            ReadingSplitter.Maximum = Math.Max(shell.Limits.ReadingMinHeight, Panes.ActualHeight - shell.Limits.ListMinHeight);
            ReadingSplitter.Value = shell.ReadingPaneHeight;

            // 待寄匣、聯絡人或助手取代清單與閱讀區：兩者都還在格線中，只是不顯示，網頁區因此不會重新載入
            bool outbox = context.Workspace.IsOutboxShown && context.Outbox is not null;
            bool contacts = context.Workspace.IsContactsShown && context.Contacts is not null;
            bool assistant = context.Workspace.IsAssistantShown && context.AskMailbox is not null;
            bool replaced = outbox || contacts || assistant || calendar;
            ContentPanes.Visibility = replaced ? Visibility.Collapsed : Visibility.Visible;
            OutboxPane.Visibility = outbox ? Visibility.Visible : Visibility.Collapsed;
            ContactsPane.Visibility = contacts ? Visibility.Visible : Visibility.Collapsed;
            AssistantPane.Visibility = assistant ? Visibility.Visible : Visibility.Collapsed;
            CalendarPane.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;

            context.Workspace.Focus.SetAvailable(FocusRegion.Navigation, true);
            context.Workspace.Focus.SetAvailable(FocusRegion.Reading, (!replaced && ReadingPane.Visibility == Visibility.Visible) || (calendar && context.Calendar!.IsSidePaneOpen));
            context.Workspace.Focus.SetAvailable(FocusRegion.List, replaced || ListPane.Visibility == Visibility.Visible);
            context.Workspace.Focus.SetAvailable(FocusRegion.Assistant, ReadingPane.IsAssistantOpen && !replaced && ReadingPane.Visibility == Visibility.Visible);
            if (contacts)
            {
                // 聯絡人的詳情是閱讀區域
                context.Workspace.Focus.SetAvailable(FocusRegion.Reading, true);
            }
        }
        finally
        {
            _applyingLayout = false;
        }
    }
}
