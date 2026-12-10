using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 行事曆的顏色：使用者或伺服器的顏色（<c>#RRGGBB</c>），沒有時是設計系統的識別色。介面依主題調整亮度以維持對比，
/// 高對比主題中改用系統的色彩。
/// </summary>
/// <param name="Hex">本機或伺服器的顏色；都沒有時為 <see langword="null"/>。</param>
/// <param name="Identity">沒有顏色時使用的識別色（1 到 8），依行事曆的識別碼決定，同一個行事曆一律相同。</param>
public sealed record CalendarColor(string? Hex, int Identity)
{
    /// <summary>行事曆的顏色：本機的優先、其次伺服器的（兩者已由行事曆清單合併），都沒有時依識別碼選一個識別色。</summary>
    public static CalendarColor Of(CalendarInfo calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return new CalendarColor(IsHex(calendar.Color) ? calendar.Color : null, IdentityOf(calendar.Id));
    }

    /// <summary>依識別碼選擇的識別色（1 到 8）。</summary>
    public static int IdentityOf(CalendarId calendar) => (int)(((calendar.Value % 8) + 8) % 8) + 1;

    /// <summary>是 <c>#RRGGBB</c> 的顏色。</summary>
    public static bool IsHex(string? color) =>
        color is { Length: 7 } && color[0] == '#' && !color.AsSpan(1).ContainsAnyExcept(HexDigits);

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef");
}

/// <summary>
/// 一次發生的識別：行事曆、資源、<c>UID</c> 與那一次的識別（不重複的事件沒有）。重新查詢或切換期間之後，
/// 鍵相同的事件沿用同一個 <see cref="CalendarEventItemViewModel"/>，畫面上的元素、選取與焦點因此保留。
/// </summary>
public readonly record struct CalendarEventKey(CalendarId Calendar, CalendarResourceId Resource, string Uid, CalendarTime? RecurrenceId)
{
    public static CalendarEventKey Of(CalendarOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        return new CalendarEventKey(occurrence.Calendar, occurrence.Resource, occurrence.Uid, occurrence.RecurrenceId);
    }
}

/// <summary>
/// 畫面上的一次發生：標題、時間、行事曆與標示；選取的狀態由檢視模型維護。重新查詢之後同一次發生（同一個 <see cref="Key"/>）
/// 沿用同一個物件，以新的內容更新，只通知真正改變的屬性；不會被拿來代表另一次發生。
/// </summary>
public sealed partial class CalendarEventItemViewModel : ObservableObject
{
    private CalendarOccurrence _occurrence;
    private string _title;
    private string _timeText;
    private string? _startText;
    private string _calendarName;
    private string _accountName;
    private CalendarColor _color;
    private DateOnly _firstDay;
    private DateOnly _lastDay;
    private string? _marksText;
    private string _automationName;
    private bool _isSelected;

    internal CalendarEventItemViewModel(
        CalendarOccurrence occurrence,
        string title,
        string timeText,
        string? startText,
        string calendarName,
        string accountName,
        CalendarColor color,
        DateOnly firstDay,
        DateOnly lastDay)
    {
        Key = CalendarEventKey.Of(occurrence);
        _occurrence = occurrence;
        _title = title;
        _timeText = timeText;
        _startText = startText;
        _calendarName = calendarName;
        _accountName = accountName;
        _color = color;
        _firstDay = firstDay;
        _lastDay = lastDay;
        List<string> marks = [];
        if (occurrence.Status == CalendarEventStatus.Cancelled)
        {
            marks.Add(CalendarStrings.Get("Mark.Cancelled"));
        }

        if (occurrence.HasUnsyncedChange)
        {
            marks.Add(CalendarStrings.Get("Mark.Unsynced"));
        }

        if (occurrence.Expansion != CalendarExpansion.Complete)
        {
            marks.Add(CalendarStrings.Get("Mark.TooFrequent"));
        }

        _marksText = marks.Count == 0 ? null : string.Join(CalendarStrings.Get("Recurrence.ListSeparator"), marks);
        _automationName = _marksText is null
            ? CalendarStrings.Format("Event.Name", title, timeText, calendarName)
            : CalendarStrings.Format("Event.NameWithMarks", title, timeText, calendarName, _marksText);
    }

    /// <summary>這一次發生的識別；同一個物件的鍵不會改變。</summary>
    public CalendarEventKey Key { get; }

    public CalendarOccurrence Occurrence => _occurrence;

    /// <summary>標題；事件沒有標題時是「（沒有標題）」。</summary>
    public string Title => _title;

    /// <summary>時間的簡短寫法（全天、時刻或日期的範圍）。</summary>
    public string TimeText => _timeText;

    /// <summary>計時的事件的開始時刻（介面語言的時間格式）；全天的事件為 <see langword="null"/>。</summary>
    public string? StartText => _startText;

    /// <summary>
    /// 月檢視與全天列中的一行：當天之內的計時事件是開始時刻加上標題；全天與跨日的事件只有標題（它們排在格子的最前面，
    /// 跨日的事件在之後的日子顯示前一天的開始時刻反而容易誤會）。
    /// </summary>
    public string LineText => _startText is null || _lastDay > _firstDay ? _title : _startText + " " + _title;

    public string CalendarName => _calendarName;

    public string AccountName => _accountName;

    public CalendarColor Color => _color;

    /// <summary>事件在本機的第一天與最後一天（全天的結束日不含，計時的事件剛好在午夜結束時不算那一天）。</summary>
    public DateOnly FirstDay => _firstDay;

    public DateOnly LastDay => _lastDay;

    public bool IsAllDay => Occurrence.IsAllDay;

    /// <summary>全天或跨越不只一天的事件：日與週檢視列在上方，月檢視排在當天的最前面。</summary>
    public bool IsAllDayOrMultiDay => IsAllDay || LastDay > FirstDay;

    public bool IsCancelled => Occurrence.Status == CalendarEventStatus.Cancelled;

    public bool IsTentative => Occurrence.Status == CalendarEventStatus.Tentative || Occurrence.MyParticipation == Core.Invites.InviteParticipation.Tentative;

    public bool HasUnsyncedChange => Occurrence.HasUnsyncedChange;

    /// <summary>重複太頻繁、只展開了一部分或只有第一次。</summary>
    public bool IsTooFrequent => Occurrence.Expansion != CalendarExpansion.Complete;

    /// <summary>標示（已取消、尚未同步、重複太頻繁）的文字；沒有時為 <see langword="null"/>。</summary>
    public string? MarksText => _marksText;

    /// <summary>自動化名稱：標題、時間、行事曆，以及標示。</summary>
    public string AutomationName => _automationName;

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>
    /// 以同一次發生的新內容（重新查詢的結果）更新，只通知值真正改變的屬性；選取的狀態不變。只能在介面執行緒上呼叫。
    /// </summary>
    internal void Update(CalendarEventItemViewModel source)
    {
        if (source.Key != Key)
        {
            throw new ArgumentException("The source is a different occurrence.", nameof(source));
        }

        (bool allDay, bool allDayOrMultiDay, bool cancelled, bool tentative, bool unsynced, bool tooFrequent) =
            (IsAllDay, IsAllDayOrMultiDay, IsCancelled, IsTentative, HasUnsyncedChange, IsTooFrequent);
        string line = LineText;
        SetProperty(ref _occurrence, source._occurrence, nameof(Occurrence));
        SetProperty(ref _title, source._title, nameof(Title));
        SetProperty(ref _timeText, source._timeText, nameof(TimeText));
        SetProperty(ref _startText, source._startText, nameof(StartText));
        SetProperty(ref _calendarName, source._calendarName, nameof(CalendarName));
        SetProperty(ref _accountName, source._accountName, nameof(AccountName));
        SetProperty(ref _color, source._color, nameof(Color));
        SetProperty(ref _firstDay, source._firstDay, nameof(FirstDay));
        SetProperty(ref _lastDay, source._lastDay, nameof(LastDay));
        SetProperty(ref _marksText, source._marksText, nameof(MarksText));
        SetProperty(ref _automationName, source._automationName, nameof(AutomationName));
        Notify(line != LineText, nameof(LineText));
        Notify(allDay != IsAllDay, nameof(IsAllDay));
        Notify(allDayOrMultiDay != IsAllDayOrMultiDay, nameof(IsAllDayOrMultiDay));
        Notify(cancelled != IsCancelled, nameof(IsCancelled));
        Notify(tentative != IsTentative, nameof(IsTentative));
        Notify(unsynced != HasUnsyncedChange, nameof(HasUnsyncedChange));
        Notify(tooFrequent != IsTooFrequent, nameof(IsTooFrequent));

        void Notify(bool changed, string name)
        {
            if (changed)
            {
                OnPropertyChanged(name);
            }
        }
    }
}

/// <summary>
/// 日與週檢視的格線上，一次發生在某一天的一段（跨午夜的事件每天一段）；或是一群重疊太多的事件中放不下的那些，
/// 以「還有 N 個」代表（<see cref="Item"/> 為 <see langword="null"/>）。
/// </summary>
/// <param name="Item">發生；「還有 N 個」為 <see langword="null"/>。</param>
/// <param name="DayIndex">在顯示的日子中的第幾天。</param>
/// <param name="StartMinute">在那一天的開始（從午夜起算的分鐘）。</param>
/// <param name="EndMinute">在那一天的結束（顯示的長度至少是最小的長度）。</param>
/// <param name="Slot">分欄的位置。</param>
public sealed record CalendarTimedSegment(CalendarEventItemViewModel? Item, int DayIndex, double StartMinute, double EndMinute, OverlapSlot Slot)
{
    /// <summary>那一天。</summary>
    public DateOnly Date { get; init; }

    /// <summary>「還有 N 個」代表的事件數；一般的段落是 0。</summary>
    public int MoreCount { get; init; }

    /// <summary>「還有 N 個」；一般的段落為 <see langword="null"/>。</summary>
    public string? MoreText => MoreCount > 0 ? CalendarStrings.Format("Month.More", MoreCount) : null;
}

/// <summary>日與週檢視中的一天：標題、是否是今天，以及上方列出的全天事件（放不下的以「還有 N 個」代表）。</summary>
public sealed class CalendarDayViewModel(DateOnly date, string header, string automationName, bool isToday, IReadOnlyList<CalendarEventItemViewModel> allDay, int allDayMore = 0)
{
    public DateOnly Date { get; } = date;

    public string Header { get; } = header;

    public string AutomationName { get; } = automationName;

    public bool IsToday { get; } = isToday;

    /// <summary>列出的全天事件。</summary>
    public IReadOnlyList<CalendarEventItemViewModel> AllDay { get; } = allDay;

    /// <summary>放不下的全天事件數。</summary>
    public int AllDayMoreCount { get; } = allDayMore;

    /// <summary>「還有 N 個」；全部放得下時為 <see langword="null"/>。</summary>
    public string? AllDayMoreText { get; } = allDayMore > 0 ? CalendarStrings.Format("Month.More", allDayMore) : null;
}

/// <summary>月檢視的一格：日期、是否在這個月與是否是今天、放得下的事件，以及放不下的數量。</summary>
public sealed class CalendarMonthCellViewModel(
    DateOnly date,
    string dayText,
    string automationName,
    bool isInMonth,
    bool isToday,
    IReadOnlyList<CalendarEventItemViewModel> shown,
    int moreCount)
{
    public DateOnly Date { get; } = date;

    /// <summary>格子左上角的日期（每個月的第一天加上月份）。</summary>
    public string DayText { get; } = dayText;

    /// <summary>日期按鈕的自動化名稱（完整的日期與事件數）；按下開啟那一天的日檢視。</summary>
    public string AutomationName { get; } = automationName;

    public bool IsInMonth { get; } = isInMonth;

    public bool IsToday { get; } = isToday;

    public IReadOnlyList<CalendarEventItemViewModel> Shown { get; } = shown;

    public int MoreCount { get; } = moreCount;

    /// <summary>「還有 N 個」；全部放得下時為 <see langword="null"/>。</summary>
    public string? MoreText { get; } = moreCount > 0 ? CalendarStrings.Format("Month.More", moreCount) : null;
}

/// <summary>議程的一列：日期的標題，或那一天的一個事件。以值比較：重新建立之後內容相同的列與原本的相等，畫面可以沿用它。</summary>
public sealed record CalendarAgendaRow
{
    private CalendarAgendaRow(DateOnly date, string? header, CalendarEventItemViewModel? item)
    {
        Date = date;
        Header = header;
        Item = item;
    }

    public DateOnly Date { get; }

    /// <summary>日期的標題；事件的列為 <see langword="null"/>。</summary>
    public string? Header { get; }

    /// <summary>事件；日期的標題為 <see langword="null"/>。</summary>
    public CalendarEventItemViewModel? Item { get; }

    public bool IsHeader => Item is null;

    /// <summary>列的自動化名稱：日期的標題，或事件的名稱（標題、時間、行事曆）。</summary>
    public string AutomationName => Header ?? Item!.AutomationName;

    internal static CalendarAgendaRow ForHeader(DateOnly date, string header) => new(date, header, null);

    internal static CalendarAgendaRow ForItem(DateOnly date, CalendarEventItemViewModel item) => new(date, null, item);
}

/// <summary>迷你月曆的一天。以值比較：重新建立之後內容相同的一天與原本的相等，畫面不必更新它。</summary>
/// <param name="Date">日期。</param>
/// <param name="Text">顯示的日期數字。</param>
/// <param name="AutomationName">完整的日期。</param>
/// <param name="IsInMonth">在迷你月曆的月份中。</param>
/// <param name="IsToday">是今天。</param>
/// <param name="IsInPeriod">在目前檢視的期間中。</param>
public sealed record CalendarMiniDayViewModel(DateOnly Date, string Text, string AutomationName, bool IsInMonth, bool IsToday, bool IsInPeriod);

/// <summary>左側窗格中的一個行事曆：名稱、顏色與是否顯示；改變顯示時寫入本機的設定。</summary>
public sealed partial class CalendarRowViewModel : ObservableObject
{
    private readonly Func<CalendarRowViewModel, bool, Task> _setVisible;
    private CalendarInfo _calendar;
    private CalendarColor _color;
    private bool _isVisible;

    internal CalendarRowViewModel(CalendarInfo calendar, Func<CalendarRowViewModel, bool, Task> setVisible)
    {
        _calendar = calendar;
        _setVisible = setVisible;
        _isVisible = !calendar.IsHidden;
        _color = CalendarColor.Of(calendar);
    }

    public CalendarInfo Calendar => _calendar;

    public CalendarId Id => _calendar.Id;

    public string Name => _calendar.Name;

    public CalendarColor Color
    {
        get => _color;
        private set => SetProperty(ref _color, value);
    }

    /// <summary>核取方塊的自動化名稱：「顯示「名稱」」。</summary>
    public string ToggleName => CalendarStrings.Format("Calendars.Show", _calendar.Name);

    /// <summary>在檢視中顯示；改變時寫入本機的隱藏設定。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value))
            {
                _ = _setVisible(this, value);
            }
        }
    }

    internal void SetVisibleSilently(bool visible) => SetProperty(ref _isVisible, visible, nameof(IsVisible));

    /// <summary>以新讀到的內容更新（同一個行事曆）：列保留，鍵盤焦點不會因為重新讀取而離開核取方塊。</summary>
    internal void Update(CalendarInfo calendar)
    {
        bool renamed = calendar.Name != _calendar.Name;
        _calendar = calendar;
        Color = CalendarColor.Of(calendar);
        SetVisibleSilently(!calendar.IsHidden);
        if (renamed)
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ToggleName));
        }
    }
}

/// <summary>左側窗格中一個帳號的行事曆；帳號沒有開啟行事曆同步時只有提示。</summary>
public sealed partial class CalendarAccountGroupViewModel(
    Core.Mailbox.AccountId account,
    string name,
    IReadOnlyList<CalendarRowViewModel> calendars,
    bool syncEnabled,
    bool canOpenSettings) : ObservableObject
{
    private string? _statusText;

    public Core.Mailbox.AccountId Account { get; } = account;

    public string Name { get; } = name;

    public IReadOnlyList<CalendarRowViewModel> Calendars { get; } = calendars;

    /// <summary>帳號開啟了行事曆同步。</summary>
    public bool IsSyncEnabled { get; } = syncEnabled;

    /// <summary>沒有開啟同步時的提示「在帳號設定中開啟行事曆同步」；開啟時為 <see langword="null"/>。</summary>
    public string? EnableHint { get; } = syncEnabled ? null : CalendarStrings.Get("Calendars.EnableHint");

    /// <summary>提示旁邊有「帳號設定」的按鈕。</summary>
    public bool CanOpenSettings { get; } = !syncEnabled && canOpenSettings;

    /// <summary>同步中或錯誤的狀態；閒置時為 <see langword="null"/>。</summary>
    public string? StatusText
    {
        get => _statusText;
        internal set => SetProperty(ref _statusText, value);
    }

    /// <summary>「帳號設定」按鈕的自動化名稱。</summary>
    public string OpenSettingsName { get; } = CalendarStrings.Format("Calendars.OpenSettings.Name", name);
}
