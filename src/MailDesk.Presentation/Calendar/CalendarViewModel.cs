using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 行事曆：工作區的一種模式（導覽軌的「行事曆」，取代清單與閱讀區）。左側是迷你月曆與依帳號分組的行事曆清單，上方是今天、
/// 上一段、下一段、期間的名稱、檢視的切換與重新整理，中間是日、週、月或議程的檢視，選取事件時右側顯示唯讀的詳情。
/// </summary>
/// <remarks>
/// <para>
/// 發生的查詢在背景執行，結果在背景排好版之後一次換上；結果到達之前畫面保留上一次的內容。較舊的查詢結果以世代編號丟棄。
/// 行事曆的內容、清單或同步狀態改變時重新查詢（只在行事曆顯示中時；不在顯示時等下次開啟）。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed partial class CalendarViewModel : ObservableObject, ICalendarOccurrenceNavigator, IDisposable
{
    /// <summary>格線上事件的最小顯示長度（分鐘）：長度為零或很短的事件延長到這麼長，重疊也以它判斷。</summary>
    public const double MinimumDisplayMinutes = 20;

    /// <summary>月檢視每格預設放得下的列數（含「還有 N 個」）。</summary>
    public const int DefaultMonthCellCapacity = 4;

    /// <summary>週檢視中一群重疊的事件最多的欄數；更多時最後一欄是「還有 N 個」。</summary>
    public const int MaxWeekColumns = 4;

    /// <summary>日檢視中一群重疊的事件最多的欄數。</summary>
    public const int MaxDayColumns = 12;

    /// <summary>日與週檢視上方每天最多的全天事件列數（含「還有 N 個」）。</summary>
    public const int MaxAllDayRows = 3;

    /// <summary>沒有今天時日與週檢視開啟時捲到的時刻（上午 8 點）。</summary>
    public const double MorningMinute = 8 * 60;

    private readonly CalendarServices _services;
    private CancellationToken _cancellation = CancellationToken.None;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _detailLoad;
    private ITimer? _clock;
    private long _generation;
    private CalendarViewMode _mode = CalendarViewMode.Week;
    private DateOnly _anchor;
    private CalendarPeriod _period;
    private CalendarFrame? _frame;
    private DateOnly _miniMonth;
    private Dictionary<CalendarId, CalendarInfo> _calendars = [];
    private Dictionary<AccountId, string> _accountNames = [];
    private CalendarEventItemViewModel? _selected;
    private CalendarDetailsViewModel? _details;
    private CalendarEventEditorViewModel? _editor;
    private CalendarOccurrenceTarget? _pendingTarget;
    private TaskCompletionSource<bool>? _pendingResult;
    private int _monthCellCapacity = DefaultMonthCellCapacity;
    private bool _isLoading;
    private bool _activated;
    private bool _dirty = true;
    private bool _disposed;
    private double _nowMinute;
    private int _todayIndex = -1;
    private string? _syncStatusText;
    private IReadOnlyList<CalendarAccountGroupViewModel> _accountGroups = [];
    private IReadOnlyList<CalendarMiniDayViewModel> _miniDays = [];
    private bool _refreshingCalendars;
    private bool _refreshCalendarsAgain;
    private bool _calendarsLoaded;
    private string? _groupsShape;
    private DateOnly _clockDay;

    public CalendarViewModel(CalendarServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _anchor = Today;
        _miniMonth = FirstOfMonth(_anchor);
        _period = CalendarPeriods.For(_mode, _anchor, services.FirstDayOfWeek);
        TodayCommand = new RelayCommand(GoToday);
        PreviousCommand = new RelayCommand(GoPrevious);
        NextCommand = new RelayCommand(GoNext);
        RefreshCommand = new RelayCommand(RefreshNow);
        SetModeCommand = new RelayCommand<CalendarViewMode>(mode => Mode = mode);
        CloseDetailsCommand = new RelayCommand(() => CloseDetails());
        LoadMoreCommand = new RelayCommand(LoadMore, () => Mode == CalendarViewMode.Agenda);
        ActivateItemCommand = new RelayCommand<CalendarEventItemViewModel>(item =>
        {
            if (item is not null)
            {
                Activate(item);
            }
        });
        OpenDayCommand = new RelayCommand<DateOnly>(OpenDay);
        OpenOverflowCommand = new RelayCommand<DateOnly>(OpenOverflow);
        SelectDateCommand = new RelayCommand<DateOnly>(GoToDate);
        MiniPreviousCommand = new RelayCommand(() => ShowMiniMonth(_miniMonth.AddMonths(-1)));
        MiniNextCommand = new RelayCommand(() => ShowMiniMonth(_miniMonth.AddMonths(1)));
        OpenAccountSettingsCommand = new RelayCommand<CalendarAccountGroupViewModel>(
            group =>
            {
                if (group is not null)
                {
                    _services.OpenAccountSettings?.Invoke(group.Account);
                }
            },
            group => _services.OpenAccountSettings is not null);
        ViewOptions =
        [
            new(CalendarViewMode.Day, DayLabel),
            new(CalendarViewMode.Week, WeekLabel),
            new(CalendarViewMode.Month, MonthLabel),
            new(CalendarViewMode.Agenda, AgendaLabel),
        ];
        HourLabels = [.. Enumerable.Range(0, 24).Select(hour => DateTime.MinValue.AddHours(hour).ToString("t", CultureInfo.CurrentCulture))];
        WeekdayHeaders = [.. Enumerable.Range(0, 7).Select(offset =>
            CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)(((int)services.FirstDayOfWeek + offset) % 7)))];
        RebuildMiniMonth();
    }

    /// <summary>檢視改變了日與週的格線（開啟、切換期間或檢視）：外殼捲到這個時刻（從午夜起算的分鐘）。</summary>
    public event EventHandler<double>? ScrollRequested;

    public string Title { get; } = CalendarStrings.Get("Title");

    public string TodayLabel { get; } = CalendarStrings.Get("Toolbar.Today");

    public string PreviousLabel { get; } = CalendarStrings.Get("Toolbar.Previous");

    public string NextLabel { get; } = CalendarStrings.Get("Toolbar.Next");

    public string RefreshLabel { get; } = CalendarStrings.Get("Toolbar.Refresh");

    public string DayLabel { get; } = CalendarStrings.Get("Toolbar.Day");

    public string WeekLabel { get; } = CalendarStrings.Get("Toolbar.Week");

    public string MonthLabel { get; } = CalendarStrings.Get("Toolbar.Month");

    public string AgendaLabel { get; } = CalendarStrings.Get("Toolbar.Agenda");

    public string ViewSwitchName { get; } = CalendarStrings.Get("Toolbar.ViewSwitch");

    public string ToolbarName { get; } = CalendarStrings.Get("Toolbar.Name");

    public string SidebarName { get; } = CalendarStrings.Get("Sidebar.Name");

    public string MiniMonthName { get; } = CalendarStrings.Get("MiniMonth.Name");

    public string MiniPreviousLabel { get; } = CalendarStrings.Get("MiniMonth.Previous");

    public string MiniNextLabel { get; } = CalendarStrings.Get("MiniMonth.Next");

    public string CalendarsName { get; } = CalendarStrings.Get("Calendars.Name");

    public string CalendarsHeader { get; } = CalendarStrings.Get("Calendars.Header");

    public string OpenSettingsLabel { get; } = CalendarStrings.Get("Calendars.OpenSettings");

    public string ChangeColorLabel { get; } = CalendarStrings.Get("Calendars.ChangeColor");

    public string RestoreColorLabel { get; } = CalendarStrings.Get("Calendars.RestoreColor");

    public string NoCalendarsText { get; } = CalendarStrings.Get("Calendars.None");

    public string AllDayLabel { get; } = CalendarStrings.Get("Time.AllDay");

    public string ViewName { get; } = CalendarStrings.Get("View.Name");

    public string DetailsName { get; } = CalendarStrings.Get("Details.Name");

    public string CloseDetailsLabel { get; } = CalendarStrings.Get("Details.Close");

    public string LoadMoreLabel { get; } = CalendarStrings.Get("Agenda.LoadMore");

    public string NowLineName { get; } = CalendarStrings.Get("Now.Name");

    public string LocationLabel { get; } = CalendarStrings.Get("Details.Location");

    public string DescriptionLabel { get; } = CalendarStrings.Get("Details.Description");

    public string AttendeesLabel { get; } = CalendarStrings.Get("Details.Attendees");

    /// <summary>月檢視上方的星期名稱，從一週的第一天開始。</summary>
    public IReadOnlyList<string> WeekdayHeaders { get; }

    /// <summary>檢視的切換：日、週、月、議程。</summary>
    public IReadOnlyList<CalendarViewOption> ViewOptions { get; }

    /// <summary>檢視的切換目前選取的一項；選取另一項時切換檢視。</summary>
    public CalendarViewOption SelectedViewOption
    {
        get => ViewOptions.First(option => option.Mode == _mode);
        set
        {
            if (value is not null)
            {
                Mode = value.Mode;
            }
        }
    }

    /// <summary>日與週檢視左側的時刻（每小時一個）。</summary>
    public IReadOnlyList<string> HourLabels { get; }

    /// <summary>「改顏色」可以選擇的顏色。</summary>
    public IReadOnlyList<CalendarColorChoice> ColorChoices { get; } = CalendarColorChoice.All;

    /// <summary>行事曆正顯示在工作區中：導覽軌的項目是目前所在的項目。</summary>
    public bool IsCurrent => _services.Workspace.IsCalendarShown;

    public DayOfWeek FirstDayOfWeek => _services.FirstDayOfWeek;

    /// <summary>目前的檢視；改變時重新查詢。</summary>
    public CalendarViewMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedViewOption));
            LoadMoreCommand.NotifyCanExecuteChanged();
            Navigate(_anchor);
        }
    }

    /// <summary>畫面上的期間（結果到達時才換上）。</summary>
    public CalendarPeriod DisplayedPeriod => _frame?.Period ?? _period;

    /// <summary>畫面上的檢視（結果到達時才換上）。</summary>
    public CalendarViewMode DisplayedMode => DisplayedPeriod.Mode;

    public bool IsDayOrWeek => DisplayedMode is CalendarViewMode.Day or CalendarViewMode.Week;

    public bool IsMonth => DisplayedMode == CalendarViewMode.Month;

    public bool IsAgenda => DisplayedMode == CalendarViewMode.Agenda;

    /// <summary>期間的名稱。</summary>
    public string PeriodTitle => _frame?.Title ?? CalendarFrame.TitleOf(_period, CultureInfo.CurrentCulture);

    /// <summary>日與週檢視的日子。</summary>
    public IReadOnlyList<CalendarDayViewModel> Days => _frame?.Days ?? [];

    /// <summary>日與週檢視上方的全天事件列的最大數量（決定那一列的高度）。</summary>
    public int AllDayRows => Days.Count == 0 ? 0 : Days.Max(day => day.AllDay.Count + (day.AllDayMoreCount > 0 ? 1 : 0));

    /// <summary>日與週檢視格線上的計時事件段落。</summary>
    public IReadOnlyList<CalendarTimedSegment> Segments => _frame?.Segments ?? [];

    /// <summary>月檢視的格子，依日期排列（每週 7 格）。</summary>
    public IReadOnlyList<CalendarMonthCellViewModel> MonthCells => _frame?.MonthCells ?? [];

    /// <summary>月檢視的週數。</summary>
    public int MonthWeeks => MonthCells.Count / 7;

    /// <summary>議程的列（日期的標題與事件）。</summary>
    public IReadOnlyList<CalendarAgendaRow> AgendaRows => _frame?.AgendaRows ?? [];

    /// <summary>議程沒有任何事件時的說明；有事件或不是議程時為 <see langword="null"/>。</summary>
    public string? AgendaEmptyText => IsAgenda && _frame is not null && AgendaRows.Count == 0 ? CalendarStrings.Get("Agenda.Empty") : null;

    /// <summary>畫面上所有事件，依方向鍵移動的順序。</summary>
    public IReadOnlyList<CalendarEventItemViewModel> Items => _frame?.Ordered ?? [];

    /// <summary>正在查詢；畫面仍是上一次的內容。</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>月檢視每格放得下的列數（含「還有 N 個」）；由外殼依格子的高度設定，改變時重新排版。</summary>
    public int MonthCellCapacity
    {
        get => _monthCellCapacity;
        set
        {
            int capacity = Math.Max(1, value);
            if (SetProperty(ref _monthCellCapacity, capacity) && Mode == CalendarViewMode.Month)
            {
                Reload();
            }
        }
    }

    /// <summary>目前時間線的位置（從午夜起算的分鐘），每分鐘更新。</summary>
    public double NowMinute
    {
        get => _nowMinute;
        private set => SetProperty(ref _nowMinute, value);
    }

    /// <summary>今天在日與週檢視中的第幾天；不在畫面上時是 -1，不顯示目前時間線。</summary>
    public int TodayIndex
    {
        get => _todayIndex;
        private set => SetProperty(ref _todayIndex, value);
    }

    /// <summary>選取的事件；沒有時為 <see langword="null"/>。</summary>
    public CalendarEventItemViewModel? SelectedItem => _selected;

    /// <summary>選取的事件的詳情；詳情關閉時為 <see langword="null"/>。</summary>
    public CalendarDetailsViewModel? Details
    {
        get => _details;
        private set
        {
            if (SetProperty(ref _details, value))
            {
                OnPropertyChanged(nameof(IsDetailsOpen));
                OnPropertyChanged(nameof(IsSidePaneOpen));
            }
        }
    }

    /// <summary>右側顯示詳情。</summary>
    public bool IsDetailsOpen => _details is not null;

    /// <summary>右側的事件編輯器；沒有開啟時為 <see langword="null"/>。開著時右側顯示它而不是詳情。</summary>
    public CalendarEventEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            if (SetProperty(ref _editor, value))
            {
                OnPropertyChanged(nameof(IsEditorOpen));
                OnPropertyChanged(nameof(IsSidePaneOpen));
            }
        }
    }

    /// <summary>右側顯示事件編輯器。</summary>
    public bool IsEditorOpen => _editor is not null;

    /// <summary>右側有內容（詳情或編輯器）。</summary>
    public bool IsSidePaneOpen => _details is not null || _editor is not null;

    /// <summary>可以新增與編輯事件（有事件的編輯服務）。</summary>
    public bool CanEditEvents => _services.Editor is not null;

    /// <summary>最近一次詳情的讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentDetailLoad { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次查詢；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次行事曆清單的讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentCalendarsLoad { get; private set; } = Task.CompletedTask;

    /// <summary>迷你月曆的月份名稱。</summary>
    public string MiniMonthTitle => _miniMonth.ToString("Y", CultureInfo.CurrentCulture);

    /// <summary>迷你月曆的日子（整週）。</summary>
    public IReadOnlyList<CalendarMiniDayViewModel> MiniDays
    {
        get => _miniDays;
        private set => SetProperty(ref _miniDays, value);
    }

    /// <summary>依帳號分組的行事曆。</summary>
    public IReadOnlyList<CalendarAccountGroupViewModel> AccountGroups
    {
        get => _accountGroups;
        private set
        {
            if (SetProperty(ref _accountGroups, value))
            {
                OnPropertyChanged(nameof(HasNoAccounts));
            }
        }
    }

    /// <summary>沒有任何可以同步行事曆的帳號。</summary>
    public bool HasNoAccounts => _accountGroups.Count == 0;

    /// <summary>同步中或有帳號無法同步的說明；閒置時為 <see langword="null"/>。</summary>
    public string? SyncStatusText
    {
        get => _syncStatusText;
        private set => SetProperty(ref _syncStatusText, value);
    }

    public IRelayCommand TodayCommand { get; }

    public IRelayCommand PreviousCommand { get; }

    public IRelayCommand NextCommand { get; }

    public IRelayCommand RefreshCommand { get; }

    public IRelayCommand<CalendarViewMode> SetModeCommand { get; }

    public IRelayCommand CloseDetailsCommand { get; }

    public IRelayCommand LoadMoreCommand { get; }

    /// <summary>按下事件：選取並開啟詳情。</summary>
    public IRelayCommand<CalendarEventItemViewModel> ActivateItemCommand { get; }

    /// <summary>開啟某一天的日檢視（月檢視的日期與「還有 N 個」）。</summary>
    public IRelayCommand<DateOnly> OpenDayCommand { get; }

    /// <summary>日與週檢視的「還有 N 個」：週檢視開啟那一天的日檢視，日檢視改以議程列出那一天起的所有事件。</summary>
    public IRelayCommand<DateOnly> OpenOverflowCommand { get; }

    /// <summary>迷你月曆選擇日期：目前的檢視跳到那一天。</summary>
    public IRelayCommand<DateOnly> SelectDateCommand { get; }

    public IRelayCommand MiniPreviousCommand { get; }

    public IRelayCommand MiniNextCommand { get; }

    public IRelayCommand<CalendarAccountGroupViewModel> OpenAccountSettingsCommand { get; }

    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_services.Time.GetUtcNow(), _services.Time.LocalTimeZone).DateTime);

    /// <summary>開始追蹤工作區的模式、行事曆與同步的改變，讀取行事曆清單；行事曆已在顯示時立即查詢。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_activated)
        {
            return CurrentLoad;
        }

        _activated = true;
        _cancellation = cancellationToken;
        _services.Workspace.PropertyChanged += OnWorkspaceChanged;
        _services.Occurrences.Changed += OnDataChanged;
        _services.Calendars.Changed += OnCalendarsChanged;
        _services.Accounts.Changed += OnCalendarsChanged;
        _services.Sync.StatusChanged += OnSyncChanged;
        RefreshCalendars();
        if (IsCurrent)
        {
            OnShown();
        }

        return CurrentLoad;
    }

    /// <summary>以行事曆取代清單與閱讀區（導覽軌的「行事曆」與「前往行事曆」命令）；已在顯示時重新查詢。</summary>
    public void Open()
    {
        if (IsCurrent)
        {
            Reload();
            return;
        }

        _services.Workspace.ShowCalendar();
    }

    /// <summary>回到今天。</summary>
    public void GoToday()
    {
        ShowMiniMonth(FirstOfMonth(Today));
        Navigate(Today);
    }

    /// <summary>上一段。</summary>
    public void GoPrevious() => Navigate(CalendarPeriods.Step(_mode, _anchor, -1));

    /// <summary>下一段。</summary>
    public void GoNext() => Navigate(CalendarPeriods.Step(_mode, _anchor, 1));

    /// <summary>目前的檢視跳到包含那一天的期間（迷你月曆的選擇）。</summary>
    public void GoToDate(DateOnly date)
    {
        ShowMiniMonth(FirstOfMonth(date));
        Navigate(date);
    }

    /// <summary>開啟那一天的日檢視（月檢視的日期與「還有 N 個」）。</summary>
    public void OpenDay(DateOnly date)
    {
        _anchor = date;
        Mode = CalendarViewMode.Day;
        if (_period.Start != date)
        {
            Navigate(date);
        }
    }

    /// <summary>日與週檢視的「還有 N 個」：週檢視開啟那一天的日檢視；日檢視放不下時改以議程列出那一天起的事件。</summary>
    public void OpenOverflow(DateOnly date)
    {
        if (DisplayedMode == CalendarViewMode.Day)
        {
            _anchor = date;
            Mode = CalendarViewMode.Agenda;
            return;
        }

        OpenDay(date);
    }

    /// <summary>議程往後再載入 30 天。</summary>
    public void LoadMore()
    {
        if (_mode != CalendarViewMode.Agenda)
        {
            return;
        }

        _period = CalendarPeriods.Extend(_period);
        Reload();
    }

    /// <summary>重新整理：立即同步所有開啟行事曆同步的帳號，並重新查詢。</summary>
    public void RefreshNow()
    {
        _services.Sync.SyncNow();
        Reload();
    }

    /// <summary>下方向鍵：選取下一個事件；沒有選取時選取第一個。已在最後時不變。</summary>
    public void SelectNext() => MoveBy(1);

    /// <summary>上方向鍵：選取上一個事件；沒有選取時選取最後一個。已在最前時不變。</summary>
    public void SelectPrevious() => MoveBy(-1);

    /// <summary>右方向鍵：選取之後有事件的第一天的第一個事件；沒有選取時如同下方向鍵。</summary>
    public void SelectNextDay() => MoveByDay(1);

    /// <summary>左方向鍵：選取之前有事件的最近一天的第一個事件；沒有選取時如同上方向鍵。</summary>
    public void SelectPreviousDay() => MoveByDay(-1);

    /// <summary>選取一個事件；詳情開著時改為顯示它的詳情。</summary>
    public void Select(CalendarEventItemViewModel? item)
    {
        if (ReferenceEquals(item, _selected))
        {
            return;
        }

        if (_selected is not null)
        {
            _selected.IsSelected = false;
        }

        _selected = item;
        if (item is not null)
        {
            item.IsSelected = true;
        }

        OnPropertyChanged(nameof(SelectedItem));
        if (_details is not null)
        {
            ShowDetails(item);
        }
    }

    /// <summary>按下事件：選取它並開啟詳情。編輯器開著時先離開編輯器（有修改時確認），使用者選擇繼續編輯時不改變。</summary>
    public void Activate(CalendarEventItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_editor is not null)
        {
            CurrentEditorChange = ActivateAfterEditorAsync(item);
            return;
        }

        Select(item);
        OpenDetails();
    }

    /// <summary>最近一次開啟或離開編輯器的工作；供呼叫端與測試等待，這個工作本身不會失敗。</summary>
    public Task CurrentEditorChange { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 新增事件：在右側開啟新事件的編輯器。<paramref name="start"/> 與 <paramref name="end"/> 是選取的時間格（全天列與月的格子是日期，結束不含）；
    /// 沒有時由編輯器決定預設的時間。已有編輯器時先離開它（有修改時確認）。傳回是否開啟了編輯器。
    /// </summary>
    public Task<bool> NewEventAsync(CalendarTime? start = null, CalendarTime? end = null)
    {
        Task<bool> opening = OpenEditorAsync(factory => factory.CreateAsync(start, end, _cancellation)!);
        CurrentEditorChange = opening;
        return opening;
    }

    /// <summary>
    /// 編輯事件（沒有指定時是選取的事件）：在右側開啟它的編輯器。事件已不存在或唯讀時不開啟並以短暫通知說明。
    /// 已有編輯器時先離開它（有修改時確認）。傳回是否開啟了編輯器。
    /// </summary>
    public Task<bool> EditAsync(CalendarEventItemViewModel? item = null)
    {
        CalendarOccurrence? occurrence = (item ?? _selected)?.Occurrence;
        if (occurrence is null)
        {
            return Task.FromResult(false);
        }

        Task<bool> opening = OpenEditorAsync(factory => factory.OpenAsync(occurrence.Resource, occurrence.RecurrenceId, _cancellation));
        CurrentEditorChange = opening;
        return opening;
    }

    /// <summary>離開編輯器（換事件、新增事件之前）：有修改時先確認。沒有編輯器時傳回 <see langword="true"/>；使用者選擇繼續編輯時傳回 <see langword="false"/>。</summary>
    public Task<bool> TryCloseEditorAsync() => _editor is { } editor ? editor.TryCloseAsync() : Task.FromResult(true);

    /// <summary>
    /// Esc：編輯器開著時交給編輯器（依序關閉它的彈出內容，最後關閉編輯器，有修改時先確認），否則關閉詳情。
    /// 右側沒有內容時回傳 <see langword="false"/>。
    /// </summary>
    public bool HandleEscape() => _editor is { } editor ? editor.HandleEscape() : CloseDetails();

    private async Task<bool> OpenEditorAsync(Func<CalendarEventEditorFactory, Task<CalendarEventEditorViewModel?>> open)
    {
        try
        {
            if (_services.Editor is not { } factory || !await TryCloseEditorAsync())
            {
                return false;
            }

            CalendarEventEditorViewModel? editor = await open(factory);
            if (editor is null)
            {
                _services.ShowNotice?.Invoke(CalendarStrings.Get("Notice.NotEditable"));
                return false;
            }

            // 編輯中右側只顯示編輯器；離開編輯器時右側關閉，選取不變
            CloseDetails();
            editor.Closed += OnEditorClosed;
            editor.Saved += OnEditorSaved;
            Editor = editor;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            return false;
        }
    }

    private async Task ActivateAfterEditorAsync(CalendarEventItemViewModel item)
    {
        try
        {
            if (await TryCloseEditorAsync())
            {
                Select(item);
                OpenDetails();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private void OnEditorClosed(object? sender, EventArgs e)
    {
        if (sender is CalendarEventEditorViewModel editor)
        {
            editor.Closed -= OnEditorClosed;
            editor.Saved -= OnEditorSaved;
            if (ReferenceEquals(_editor, editor))
            {
                Editor = null;
            }
        }
    }

    /// <summary>Enter：開啟選取的事件的詳情；沒有選取時不做任何事。</summary>
    public bool OpenDetails()
    {
        if (_selected is null)
        {
            return false;
        }

        if (_details?.Item != _selected)
        {
            ShowDetails(_selected);
        }

        return true;
    }

    /// <summary>Esc：關閉詳情；選取不變。詳情沒有開啟時回傳 <see langword="false"/>。</summary>
    public bool CloseDetails()
    {
        if (_details is null)
        {
            return false;
        }

        _detailLoad?.Cancel();
        Details = null;
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>從主視窗以外的地方（邀請卡片、獨立閱讀視窗）呼叫時同樣切換到行事曆；結果見 <see cref="GoToOccurrenceAsync"/>。</remarks>
    public void ShowOccurrence(CalendarOccurrenceTarget target) => _ = GoToOccurrenceAsync(target);

    /// <summary>那一次發生作為「前往某一次發生」的目標。</summary>
    public static CalendarOccurrenceTarget TargetOf(CalendarOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        return new CalendarOccurrenceTarget(occurrence.Calendar, occurrence.Resource, occurrence.RecurrenceId, occurrence.StartsAt);
    }

    /// <summary>
    /// 切換到行事曆、跳到某一次發生並選取它、開啟詳情（邀請卡片的「在行事曆中檢視」）。以資源與那一次的識別找到它
    /// （例外被移到別的時間時仍然找得到）；不知道是哪一次時取開始時刻相同、或那一天最早的一次。找不到時（行事曆已隱藏、事件已刪除）
    /// 留在那一天並以短暫通知說明。
    /// </summary>
    /// <returns>找到並選取了那一次發生。</returns>
    public Task<bool> GoToOccurrenceAsync(CalendarOccurrenceTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _pendingResult?.TrySetResult(false);
        _pendingTarget = target;
        _pendingResult = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> result = _pendingResult.Task;
        DateOnly date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(target.StartsAt, _services.Time.LocalTimeZone).DateTime);
        ShowMiniMonth(FirstOfMonth(date));
        if (!IsCurrent)
        {
            _anchor = date;
            _period = CalendarPeriods.For(_mode, date, FirstDayOfWeek);
            _dirty = true;
            _services.Workspace.ShowCalendar();
        }
        else
        {
            Navigate(date, force: true);
        }

        return result;
    }

    /// <summary>以本機的顏色顯示行事曆（<c>#RRGGBB</c>）。</summary>
    public Task SetColorAsync(CalendarRowViewModel row, string color)
    {
        ArgumentNullException.ThrowIfNull(row);
        return RunAsync(() => _services.Display.SetColorAsync(row.Id, color, _cancellation));
    }

    /// <summary>恢復伺服器的顏色（去掉本機的顏色）。</summary>
    public Task RestoreColorAsync(CalendarRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return RunAsync(() => _services.Display.SetColorAsync(row.Id, null, _cancellation));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Workspace.PropertyChanged -= OnWorkspaceChanged;
        _services.Occurrences.Changed -= OnDataChanged;
        _services.Calendars.Changed -= OnCalendarsChanged;
        _services.Accounts.Changed -= OnCalendarsChanged;
        _services.Sync.StatusChanged -= OnSyncChanged;
        _load?.Cancel();
        _load?.Dispose();
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _clock?.Dispose();
        _pendingResult?.TrySetResult(false);
    }

    private void Navigate(DateOnly anchor, bool force = false)
    {
        CalendarPeriod period = CalendarPeriods.For(_mode, anchor, FirstDayOfWeek);
        _anchor = anchor;
        if (!force && period == _period && _frame?.Period == period)
        {
            return;
        }

        _period = period;
        Reload();
    }

    /// <summary>重新查詢目前的期間；行事曆不在顯示時等下次開啟。</summary>
    private void Reload()
    {
        if (_disposed)
        {
            return;
        }

        if (!IsCurrent || !_activated || !_calendarsLoaded)
        {
            _dirty = true;
            return;
        }

        _dirty = false;
        _load?.Cancel();
        _load?.Dispose();
        _load = CancellationTokenSource.CreateLinkedTokenSource(_cancellation);
        long generation = ++_generation;
        IsLoading = true;
        CurrentLoad = LoadAsync(generation, _period, _load.Token);
    }

    private async Task LoadAsync(long generation, CalendarPeriod period, CancellationToken cancellationToken)
    {
        try
        {
            CalendarServices services = _services;
            IReadOnlyDictionary<CalendarId, CalendarInfo> calendars = _calendars;
            IReadOnlyDictionary<AccountId, string> accounts = _accountNames;
            TimeZoneInfo zone = services.Time.LocalTimeZone;
            DateOnly today = Today;
            int capacity = _monthCellCapacity;
            CultureInfo culture = CultureInfo.CurrentCulture;
            DayOfWeek firstDay = FirstDayOfWeek;

            // 只有最新的一次查詢會換上，所以它開始時的畫面就是換上時的畫面；沿用的是那個畫面與之前幾個畫面中的事件
            IReadOnlyDictionary<CalendarEventKey, CalendarKnownEvent>? previous = _frame?.Known;

            // 查詢與排版都在背景執行，介面執行緒只換上排好的畫面
            CalendarFrame frame = await Task.Run(
                async () =>
                {
                    (DateOnly start, DateOnly end) = CalendarPeriods.VisibleRange(period, firstDay);
                    IReadOnlyList<CalendarOccurrence> occurrences = await services.Occurrences.GetOccurrencesAsync(
                        CalendarPeriods.ToWindow(start, end, zone),
                        CalendarOccurrenceFilter.Visible,
                        cancellationToken).ConfigureAwait(false);
                    return CalendarFrame.Build(period, firstDay, occurrences, calendars, accounts, zone, today, capacity, culture, previous);
                },
                cancellationToken).ConfigureAwait(false);
            await OnUiAsync(() => Apply(generation, frame)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 被較新的查詢取代或檢視關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            await OnUiAsync(() =>
            {
                if (generation == _generation)
                {
                    IsLoading = false;
                }
            }).ConfigureAwait(false);
        }
    }

    private void Apply(long generation, CalendarFrame frame)
    {
        if (generation != _generation || _disposed)
        {
            return;
        }

        CalendarFrame? previous = _frame;
        CalendarEventItemViewModel? previousSelection = _selected;
        CalendarOccurrenceTarget? keep = _selected is { } selected ? TargetOf(selected.Occurrence) : null;

        // 沿用的事件先換上新的內容（只通知改變的屬性），畫面上原本的元素跟著更新而不重建
        foreach ((CalendarEventItemViewModel reused, CalendarEventItemViewModel content) in frame.Updates)
        {
            reused.Update(content);
        }

        _frame = frame;
        IsLoading = false;
        UpdateClock();
        OnPropertyChanged(string.Empty);
        RebuildMiniMonth();

        // 選取以事件的識別保存：重新查詢之後選取同一次發生；找不到時清除選取並關閉詳情
        if (_pendingTarget is { } target)
        {
            // 要前往的那一次在日或週檢視中被「還有 N 個」代表時，改到日檢視（日檢視也放不下時改到那一天起的議程）再選取它
            if (Find(target, frame.All) is { } behind && !frame.Ordered.Contains(behind) && frame.Period.Mode is CalendarViewMode.Day or CalendarViewMode.Week)
            {
                DateOnly day = behind.FirstDay > frame.VisibleStart ? behind.FirstDay : frame.VisibleStart;
                if (frame.Period.Mode == CalendarViewMode.Week)
                {
                    OpenDay(day);
                }
                else
                {
                    _anchor = day;
                    Mode = CalendarViewMode.Agenda;
                }

                return;
            }

            _pendingTarget = null;
            CalendarEventItemViewModel? found = Find(target);
            _selected = null;
            if (found is not null)
            {
                Select(found);
                OpenDetails();
            }
            else
            {
                Select(null);
                CloseDetails();
                _services.ShowNotice?.Invoke(CalendarStrings.Get(
                    _calendars.TryGetValue(target.Calendar, out CalendarInfo? calendar) && calendar.IsHidden ? "Notice.GoToHidden" : "Notice.GoToMissing"));
            }

            _pendingResult?.TrySetResult(found is not null);
            _pendingResult = null;
        }
        else
        {
            CalendarEventItemViewModel? same = keep is null ? null : Find(keep);
            _selected = null;
            if (same is not null)
            {
                Select(same);
            }
            else
            {
                OnPropertyChanged(nameof(SelectedItem));
                CloseDetails();
            }
        }

        // 事件會被下一個畫面沿用：不再選取的那一個要清掉標示，不然它再出現時仍然顯示為選取
        if (previousSelection is not null && !ReferenceEquals(previousSelection, _selected))
        {
            previousSelection.IsSelected = false;
        }

        if (IsDayOrWeek && (previous is null || previous.Period != frame.Period || previous.Period.Mode != frame.Period.Mode))
        {
            ScrollRequested?.Invoke(this, _selected is { IsAllDay: false } item && Segments.FirstOrDefault(segment => segment.Item == item) is { } segment
                ? Math.Max(0, segment.StartMinute - 30)
                : TodayIndex >= 0 ? Math.Max(0, NowMinute - 60) : MorningMinute);
        }
    }

    private CalendarEventItemViewModel? Find(CalendarOccurrenceTarget target) => Find(target, Items);

    private static CalendarEventItemViewModel? Find(CalendarOccurrenceTarget target, IReadOnlyList<CalendarEventItemViewModel> items)
    {
        List<CalendarEventItemViewModel> same = [.. items.Where(item => item.Occurrence.Calendar == target.Calendar && item.Occurrence.Resource == target.Resource)];
        return (target.RecurrenceId is { } id ? same.FirstOrDefault(item => item.Occurrence.RecurrenceId == id) : null)
            ?? same.FirstOrDefault(item => item.Occurrence.StartsAt == target.StartsAt)
            ?? (target.RecurrenceId is null ? same.OrderBy(item => (item.Occurrence.StartsAt - target.StartsAt).Duration()).FirstOrDefault() : null);
    }

    private void MoveBy(int step)
    {
        IReadOnlyList<CalendarEventItemViewModel> items = Items;
        if (items.Count == 0)
        {
            return;
        }

        int index = _selected is null ? -1 : IndexOf(items, _selected);
        int next = index < 0 ? (step > 0 ? 0 : items.Count - 1) : Math.Clamp(index + step, 0, items.Count - 1);
        Select(items[next]);
    }

    private void MoveByDay(int step)
    {
        IReadOnlyList<CalendarEventItemViewModel> items = Items;
        if (_selected is null || items.Count == 0)
        {
            MoveBy(step);
            return;
        }

        DateOnly visibleStart = _frame!.VisibleStart;
        DateOnly current = DayOf(_selected, visibleStart);
        CalendarEventItemViewModel? target = step > 0
            ? items.FirstOrDefault(item => DayOf(item, visibleStart) > current)
            : items.Where(item => DayOf(item, visibleStart) < current).GroupBy(item => DayOf(item, visibleStart)).LastOrDefault()?.First();
        if (target is not null)
        {
            Select(target);
        }

        static DateOnly DayOf(CalendarEventItemViewModel item, DateOnly visibleStart) => item.FirstDay > visibleStart ? item.FirstDay : visibleStart;
    }

    private static int IndexOf(IReadOnlyList<CalendarEventItemViewModel> items, CalendarEventItemViewModel item)
    {
        for (int index = 0; index < items.Count; index++)
        {
            if (ReferenceEquals(items[index], item))
            {
                return index;
            }
        }

        return -1;
    }

    private void ShowDetails(CalendarEventItemViewModel? item)
    {
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _detailLoad = null;
        if (item is null)
        {
            Details = null;
            return;
        }

        var details = new CalendarDetailsViewModel(item, _services.Time.LocalTimeZone, _services.OpenLink);
        Details = details;
        _detailLoad = CancellationTokenSource.CreateLinkedTokenSource(_cancellation);
        CurrentDetailLoad = Task.WhenAll(LoadDetailsAsync(details, _detailLoad.Token), LoadDetailsRoleAsync(details, _detailLoad.Token));
    }

    /// <summary>詳情的動作依我的角色：讀到角色之後才顯示（記住的角色立即可用）。</summary>
    private async Task LoadDetailsRoleAsync(CalendarDetailsViewModel details, CancellationToken cancellationToken)
    {
        if (!CanEditEvents && !CanDeleteEvents && !CanProposeTimes)
        {
            return;
        }

        CalendarEventRole role = await GetRoleAsync(details.Item);
        if (ReferenceEquals(_details, details) && !cancellationToken.IsCancellationRequested)
        {
            details.ApplyRole(role, CanEditEvents, CanDeleteEvents, CanProposeTimes);
        }
    }

    private async Task LoadDetailsAsync(CalendarDetailsViewModel details, CancellationToken cancellationToken)
    {
        try
        {
            ICalendarEventDetailsSource source = _services.Details;
            CalendarOccurrence occurrence = details.Item.Occurrence;
            CalendarEventDetails? loaded = await Task.Run(() => source.GetAsync(occurrence, cancellationToken), cancellationToken).ConfigureAwait(false);
            await OnUiAsync(() =>
            {
                if (ReferenceEquals(_details, details) && !cancellationToken.IsCancellationRequested)
                {
                    details.Apply(loaded);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 改選了其他事件或詳情已關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceContext.IsCalendarShown))
        {
            return;
        }

        OnPropertyChanged(nameof(IsCurrent));
        if (IsCurrent)
        {
            OnShown();
        }
        else
        {
            _clock?.Dispose();
            _clock = null;
        }
    }

    /// <summary>行事曆開始顯示：上次同步超過 2 分鐘的帳號立即同步；有改變或還沒查詢過時重新查詢，否則捲到上次的位置。</summary>
    private void OnShown()
    {
        _services.Sync.ViewOpened();
        StartClock();
        if (_dirty || _frame is null || _pendingTarget is not null)
        {
            Reload();
        }
        else if (IsDayOrWeek)
        {
            ScrollRequested?.Invoke(this, TodayIndex >= 0 ? Math.Max(0, NowMinute - 60) : MorningMinute);
        }
    }

    /// <summary>行事曆的內容改變：重新查詢；記住的角色（主辦人可能已經改變）重新讀取。</summary>
    private void OnDataChanged(object? sender, EventArgs e) => _services.Ui.Post(
        _ =>
        {
            _roles.Clear();
            Reload();
        },
        null);

    private void OnCalendarsChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => RefreshCalendars(), null);

    private void OnSyncChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => RefreshCalendars(), null);

    /// <summary>重新讀取行事曆清單、帳號與同步狀態；讀取進行中的要求合併成讀取結束後的再一次。讀完之後重新查詢。</summary>
    private void RefreshCalendars()
    {
        if (_disposed)
        {
            return;
        }

        if (_refreshingCalendars)
        {
            _refreshCalendarsAgain = true;
            return;
        }

        _refreshingCalendars = true;
        CurrentCalendarsLoad = RefreshCalendarsAsync();
    }

    private async Task RefreshCalendarsAsync()
    {
        try
        {
            do
            {
                _refreshCalendarsAgain = false;
                IReadOnlyList<CalendarInfo> calendars = await _services.Calendars.GetCalendarsAsync(_cancellation);
                MailboxDirectory directory = await _services.Accounts.GetAsync(_cancellation);
                IReadOnlyList<CalendarSyncStatus> statuses = _services.Sync.GetStatuses();
                List<(Account Account, bool Enabled)> accounts = [];
                foreach (AccountFolders entry in directory.Accounts.Where(entry => !entry.Account.IsLocalArchive))
                {
                    accounts.Add((entry.Account, await _services.Sync.IsEnabledAsync(entry.Account.Id, _cancellation)));
                }

                await OnUiAsync(() => ApplyCalendars(calendars, accounts, statuses));
            }
            while (_refreshCalendarsAgain && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
        }
        finally
        {
            _refreshingCalendars = false;
        }
    }

    private void ApplyCalendars(IReadOnlyList<CalendarInfo> calendars, List<(Account Account, bool Enabled)> accounts, IReadOnlyList<CalendarSyncStatus> statuses)
    {
        if (_disposed)
        {
            return;
        }

        bool changed = !SameCalendars(_calendars, calendars)
            || accounts.Any(entry => _accountNames.GetValueOrDefault(entry.Account.Id) != entry.Account.Name);
        _calendars = calendars.ToDictionary(calendar => calendar.Id);
        _accountNames = accounts.ToDictionary(entry => entry.Account.Id, entry => entry.Account.Name);
        Dictionary<AccountId, CalendarSyncStatus> statusOf = statuses.ToDictionary(status => status.Account);
        string shape = string.Join(';', accounts.Select(entry => $"{entry.Account.Id.Value}:{entry.Account.Name}:{entry.Enabled}:"
            + string.Join(',', calendars.Where(calendar => calendar.Account == entry.Account.Id).Select(calendar => calendar.Id.Value))));
        if (shape != _groupsShape)
        {
            // 帳號或行事曆的組成改變時重建；否則保留原本的列，只更新內容，鍵盤焦點才不會離開
            _groupsShape = shape;
            AccountGroups = [.. accounts.Select(entry => new CalendarAccountGroupViewModel(
                entry.Account.Id,
                entry.Account.Name,
                [.. calendars.Where(calendar => calendar.Account == entry.Account.Id).Select(calendar => new CalendarRowViewModel(calendar, SetVisibleAsync))],
                entry.Enabled,
                _services.OpenAccountSettings is not null))];
        }
        else
        {
            Dictionary<CalendarId, CalendarInfo> byId = calendars.ToDictionary(calendar => calendar.Id);
            foreach (CalendarRowViewModel row in _accountGroups.SelectMany(group => group.Calendars))
            {
                row.Update(byId[row.Id]);
            }
        }

        foreach (CalendarAccountGroupViewModel group in _accountGroups)
        {
            group.StatusText = group.IsSyncEnabled && statusOf.TryGetValue(group.Account, out CalendarSyncStatus? status) ? StatusText(status) : null;
        }
        SyncStatusText = statuses.Any(status => status.State == CalendarSyncState.Syncing) ? CalendarStrings.Get("Sync.Syncing")
            : statuses.Any(status => status.NeedsAttention || status.State == CalendarSyncState.Waiting) ? CalendarStrings.Get("Sync.Failed")
            : null;
        _calendarsLoaded = true;
        if (changed || _dirty)
        {
            Reload();
        }
    }

    private static bool SameCalendars(Dictionary<CalendarId, CalendarInfo> known, IReadOnlyList<CalendarInfo> current) =>
        known.Count == current.Count && current.All(calendar => known.TryGetValue(calendar.Id, out CalendarInfo? other) && other == calendar);

    private static string? StatusText(CalendarSyncStatus status) => status.State switch
    {
        CalendarSyncState.Syncing => CalendarStrings.Get("Sync.Account.Syncing"),
        CalendarSyncState.NeedsSignIn => CalendarStrings.Get("Sync.Account.NeedsSignIn"),
        CalendarSyncState.Failed or CalendarSyncState.Waiting => CalendarStrings.Get("Sync.Account.Failed"),
        CalendarSyncState.PausedAfterRestore => CalendarStrings.Get("Sync.Account.Paused"),
        _ => null,
    };

    private async Task SetVisibleAsync(CalendarRowViewModel row, bool visible)
    {
        try
        {
            await _services.Display.SetHiddenAsync(row.Id, !visible, _cancellation);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            row.SetVisibleSilently(!visible);
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private void ShowMiniMonth(DateOnly month)
    {
        if (_miniMonth == month)
        {
            return;
        }

        _miniMonth = month;
        OnPropertyChanged(nameof(MiniMonthTitle));
        RebuildMiniMonth();
    }

    private void RebuildMiniMonth()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        DateOnly today = Today;
        CalendarPeriod period = DisplayedPeriod;
        (DateOnly start, DateOnly end) = CalendarPeriods.MonthGrid(_miniMonth, FirstDayOfWeek);
        var days = new List<CalendarMiniDayViewModel>();
        for (DateOnly day = start; day < end; day = day.AddDays(1))
        {
            days.Add(new CalendarMiniDayViewModel(
                day,
                day.Day.ToString(culture),
                day.ToString("D", culture),
                day.Month == _miniMonth.Month,
                day == today,
                period.Contains(day)));
        }

        // 內容相同時保留原本的清單，畫面不必比對
        if (!days.SequenceEqual(_miniDays))
        {
            MiniDays = days;
        }
    }

    private void StartClock()
    {
        UpdateClock();
        if (_clock is not null)
        {
            return;
        }

        DateTimeOffset now = _services.Time.GetUtcNow();
        TimeSpan untilNextMinute = TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(now.Ticks % TimeSpan.TicksPerMinute);
        _clock = _services.Time.CreateTimer(_ => _services.Ui.Post(_ => Tick(), null), null, untilNextMinute, TimeSpan.FromMinutes(1));
    }

    /// <summary>每分鐘：目前時間線往下移；日期改變（過了午夜）時重新排版，今天的標示跟著移動。</summary>
    private void Tick()
    {
        if (_disposed || !IsCurrent)
        {
            return;
        }

        bool dayChanged = Today != _clockDay;
        UpdateClock();
        if (dayChanged)
        {
            RebuildMiniMonth();
            Reload();
        }
    }

    private void UpdateClock()
    {
        TimeZoneInfo zone = _services.Time.LocalTimeZone;
        DateTime now = TimeZoneInfo.ConvertTime(_services.Time.GetUtcNow(), zone).DateTime;
        NowMinute = now.TimeOfDay.TotalMinutes;
        DateOnly today = DateOnly.FromDateTime(now);
        _clockDay = today;
        int index = -1;
        IReadOnlyList<CalendarDayViewModel> days = Days;
        for (int i = 0; i < days.Count; i++)
        {
            if (days[i].Date == today)
            {
                index = i;
                break;
            }
        }

        TodayIndex = index;
    }

    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Ui.Post(
            _ =>
            {
                try
                {
                    action();
                    done.SetResult();
                }
                catch (Exception exception)
                {
                    done.SetException(exception);
                }
            },
            null);
        return done.Task;
    }

    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
}

/// <summary>檢視的切換中的一項。</summary>
/// <param name="Mode">檢視。</param>
/// <param name="Label">名稱。</param>
public sealed record CalendarViewOption(CalendarViewMode Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>「改顏色」可以選擇的一個顏色。</summary>
/// <param name="Hex">顏色（<c>#RRGGBB</c>）。</param>
/// <param name="Name">顏色的名稱（自動化名稱與選單的文字）。</param>
public sealed record CalendarColorChoice(string Hex, string Name)
{
    /// <summary>與帳號識別色相同色相的八個顏色。</summary>
    public static IReadOnlyList<CalendarColorChoice> All =>
    [
        new("#2B5FD9", CalendarStrings.Get("Color.Blue")),
        new("#0B7A75", CalendarStrings.Get("Color.Teal")),
        new("#2F7D32", CalendarStrings.Get("Color.Green")),
        new("#8A6100", CalendarStrings.Get("Color.Gold")),
        new("#C24A0A", CalendarStrings.Get("Color.Orange")),
        new("#C02A5B", CalendarStrings.Get("Color.Pink")),
        new("#7A45D6", CalendarStrings.Get("Color.Purple")),
        new("#55606F", CalendarStrings.Get("Color.Slate")),
    ];
}
