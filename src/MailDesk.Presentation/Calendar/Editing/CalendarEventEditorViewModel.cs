using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>編輯器的一個結果已排入待送出（建立、修改或刪除）。</summary>
/// <param name="result">編輯服務的結果（<see cref="CalendarEditOutcome.Queued"/>）。</param>
/// <param name="deleted">是刪除（或從我的行事曆移除）。</param>
public sealed class CalendarEventSavedEventArgs(CalendarEventEditResult result, bool deleted) : EventArgs
{
    public CalendarEventEditResult Result { get; } = result;

    public bool Deleted { get; } = deleted;
}

/// <summary>來賓欄位下方的一列：來賓與回覆狀態。</summary>
/// <param name="Text">顯示的文字。</param>
public sealed record CalendarGuestRow(string Text);

/// <summary>
/// 事件編輯器：新事件與既有事件的欄位（標題、時間、全天、時區、重複、地點、來賓、顯示為、提醒、描述、新事件的行事曆）、驗證、
/// 依角色的限制、暫存與送出、重複事件的範圍、刪除，以及有修改時離開前的確認。
/// </summary>
/// <remarks>
/// <para>
/// 修改只在「儲存」（有來賓而我是主辦人時是「傳送」）時送出。送出的「改成的值」以看到的值為基礎，只取代使用者改過的欄位：
/// 沒有改的時間、不能表示的重複規則與提醒、不是電子郵件位址的與會者都原樣送出，編輯服務不會把它們當成修改。
/// </para>
/// <para>
/// 來賓只能改提醒與顯示為，其他欄位唯讀並說明，另有「提議新時間」的入口。結果是 <see cref="CalendarEditOutcome.Queued"/> 時引發
/// <see cref="Saved"/> 並關閉；其他結果就地說明，編輯器保持開啟。Esc 依序關閉自動完成、範圍的詢問、時區的搜尋、自訂的重複，最後關閉編輯器
/// （有修改時先確認捨棄）。
/// </para>
/// </remarks>
public sealed partial class CalendarEventEditorViewModel : ObservableObject
{
    private readonly StringTable _text = CalendarEditingStrings.Table;
    private static readonly string[] TimeFormats = ["h\\:mm", "hh\\:mm"];

    private readonly CalendarEditorServices _services;
    private readonly EditableCalendarEvent? _event;
    private readonly CalendarEventFields _seen;
    private readonly TimeInputs _initialTime;
    private readonly CalendarInfo? _initialCalendar;
    private bool _isAllDay;
    private DateTime? _startDate;
    private string _startTime;
    private DateTime? _endDate;
    private string _endTime;
    private string? _startTimeInput;
    private string? _endTimeInput;
    private string _summary;
    private string _location;
    private string _description;
    private CalendarEditorOption<CalendarTransparency> _showAs;
    private CalendarEditorOption<CalendarInfo>? _calendar;
    private string? _problem;
    private bool _isBusy;
    private bool _isClosed;
    private bool _showErrors;

    private CalendarEventEditorViewModel(
        CalendarEditorServices services,
        EditableCalendarEvent? target,
        CalendarEventFields seen,
        IReadOnlyList<CalendarInfo> calendars,
        CalendarId? calendar)
    {
        _services = services;
        _event = target;
        _seen = seen;
        Role = target?.Role ?? CalendarEventRole.Organizer;
        _summary = seen.Summary;
        _location = seen.Location;
        _description = seen.Description;

        // 時間：全天顯示包含的最後一天；計時以事件的時區（無法辨識時以原文的位移）顯示牆上時間
        string? zoneId = seen.TimeZone is { } name && services.TimeZones.Find(name, Now) is not null ? name : null;
        string? original = zoneId is null && seen.Start.Kind == CalendarTimeKind.Instant ? seen.TimeZone ?? CalendarTimeZonePickerViewModel.OffsetText(seen.Start.Instant!.Value.Offset) : null;
        _isAllDay = seen.IsAllDay;
        if (seen.IsAllDay)
        {
            DateOnly first = seen.Start.Date!.Value;
            DateOnly last = (seen.End.Date ?? first.AddDays(1)).AddDays(-1);
            _startDate = first.ToDateTime(TimeOnly.MinValue);
            _endDate = (last < first ? first : last).ToDateTime(TimeOnly.MinValue);
            _startTime = "09:00";
            _endTime = "10:00";
            zoneId = services.TimeZones.LocalZoneId;
        }
        else
        {
            DateTime start = Wall(seen.Start, zoneId);
            DateTime end = Wall(seen.End, zoneId);
            _startDate = start.Date;
            _endDate = end.Date;
            _startTime = TimeText(start);
            _endTime = TimeText(end);
        }

        TimeZone = new CalendarTimeZonePickerViewModel(services.TimeZones, () => StartInstant() ?? Now, zoneId, original) { IsEnabled = CanEditDetails };
        TimeZone.Changed += (_, _) => TimeChanged();
        _initialTime = CurrentTimeInputs();

        ShowAsChoices =
        [
            new(CalendarTransparency.Busy, CalendarEditingStrings.Get("ShowAs.Busy")),
            new(CalendarTransparency.Free, CalendarEditingStrings.Get("ShowAs.Free")),
        ];
        _showAs = ShowAsChoices.First(choice => choice.Value == seen.Transparency);

        Calendars = [.. calendars.Select(info => new CalendarEditorOption<CalendarInfo>(info, info.Name))];
        CalendarId? current = target?.Calendar ?? calendar;
        _calendar = Calendars.FirstOrDefault(choice => choice.Value.Id == current) ?? (target is null && Calendars.Count > 0 ? Calendars[0] : null);
        _initialCalendar = _calendar?.Value;

        Recurrence = new CalendarRecurrenceEditorViewModel(
            seen.Recurrence,
            target?.RecurrenceEditable ?? true,
            target?.RecurrenceText,
            () => _startDate is { } date ? DateOnly.FromDateTime(date) : CalendarRecurrenceRules.DateOf(seen.Start) ?? DateOnly.FromDateTime(Now.DateTime),
            UntilAt,
            UntilDate);
        if (target is { IsException: true })
        {
            Recurrence.Lock(CalendarEditingStrings.Get("Recurrence.ExceptionLocked"));
        }
        else if (!CanEditDetails)
        {
            Recurrence.Lock(null);
        }

        Recurrence.Changed += (_, _) => Touch();

        Alarms = new CalendarAlarmEditorViewModel(seen.Alarms, target?.AlarmsEditable ?? true, target?.MaxAlarms ?? 5, () => _isAllDay)
        {
            IsUnrepresentable = target is { AlarmsEditable: false },
        };
        Alarms.Changed += (_, _) => Touch();

        GuestFields = new RecipientFieldsViewModel(services.Suggestions, services.ReportFailure) { Groups = services.Groups };
        GuestFields.To.SetAll(seen.Guests.Where(guest => guest.Person.Address.Length > 0).Select(guest => new EmailAddress(guest.Person.Name, guest.Person.Address)));
        GuestFields.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(GuestRows));
            OnPropertyChanged(nameof(GuestsError));
            Touch();
        };
        GuestFields.To.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecipientFieldViewModel.InputText))
            {
                OnPropertyChanged(nameof(IsDirty));
            }
        };
        UpdateSuggestionAccounts();

        ScopePrompt = new CalendarScopePromptViewModel();
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !_isBusy && (!IsNew || _calendar is not null));
        CloseCommand = new AsyncRelayCommand(TryCloseAsync);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => !_isBusy && !IsNew);
        ProposeNewTimeCommand = new AsyncRelayCommand(ProposeNewTimeAsync, () => IsGuest && _services.ProposeNewTime is not null);
    }

    /// <summary>建立、修改或刪除已排入待送出；編輯器隨後關閉。</summary>
    public event EventHandler<CalendarEventSavedEventArgs>? Saved;

    /// <summary>編輯器關閉了（儲存之後、取消、捨棄修改）；呼叫端把右側窗格換回詳情或關閉它。</summary>
    public event EventHandler? Closed;

    /// <summary>新事件。</summary>
    public bool IsNew => _event is null;

    /// <summary>要編輯的事件；新事件為 <see langword="null"/>。</summary>
    public EditableCalendarEvent? Event => _event;

    /// <summary>我的角色（新事件是主辦人）。</summary>
    public CalendarEventRole Role { get; }

    /// <summary>主辦人：可以改所有欄位。</summary>
    public bool CanEditDetails => Role == CalendarEventRole.Organizer;

    /// <summary>標題、時間、地點、描述、來賓與重複唯讀（來賓）。</summary>
    public bool IsDetailsReadOnly => !CanEditDetails;

    /// <summary>來賓：只能改提醒與顯示為。</summary>
    public bool IsGuest => Role == CalendarEventRole.Guest;

    /// <summary>看到的值（開始編輯時的欄位）。</summary>
    public CalendarEventFields Seen => _seen;

    /// <summary>標題：「新增事件」「編輯事件」或來賓的「編輯提醒」；也是編輯器的自動化名稱。</summary>
    public string Title => CalendarEditingStrings.Get(IsNew ? "Title.New" : IsGuest ? "Title.Guest" : "Title.Edit");

    /// <summary>標示的說明：來賓的限制、尚未同步、沒有可以建立事件的行事曆。</summary>
    public IReadOnlyList<string> Notices
    {
        get
        {
            List<string> notices = [];
            if (IsGuest)
            {
                notices.Add(CalendarEditingStrings.Get("Notice.Guest"));
            }

            if (_event is { HasUnsyncedChange: true })
            {
                notices.Add(CalendarStrings.Get("Notice.Unsynced"));
            }

            if (IsNew && Calendars.Count == 0)
            {
                notices.Add(CalendarEditingStrings.Get("Notice.NoCalendars"));
            }

            return notices;
        }
    }

    // ---- 文字欄位 ----

    public string SummaryLabel => _text["Field.Summary"];

    public string SummaryPlaceholder => _text["Field.Summary.Placeholder"];

    public string Summary
    {
        get => _summary;
        set
        {
            if (SetProperty(ref _summary, value ?? string.Empty))
            {
                Touch();
            }
        }
    }

    public string LocationLabel => _text["Field.Location"];

    public string Location
    {
        get => _location;
        set
        {
            if (SetProperty(ref _location, value ?? string.Empty))
            {
                Touch();
            }
        }
    }

    public string DescriptionLabel => _text["Field.Description"];

    public string Description
    {
        get => _description;
        set
        {
            if (SetProperty(ref _description, value ?? string.Empty))
            {
                Touch();
            }
        }
    }

    // ---- 時間 ----

    public string AllDayLabel => _text["Field.AllDay"];

    /// <summary>
    /// 全天。切換為全天時開始取開始的日期、結束取結束的日期；切換為計時時是開始日期的上午 9 點到 10 點（本機時區）。
    /// 切換時「顯示為」改成全天的空閒或計時的忙碌，計時的事件移除開始之後的提醒。
    /// </summary>
    public bool IsAllDay
    {
        get => _isAllDay;
        set
        {
            if (!CanEditDetails || !SetProperty(ref _isAllDay, value))
            {
                return;
            }

            if (value)
            {
                _endDate = _endDate is { } end && _startDate is { } start && end < start ? start : _endDate;
                SelectedShowAs = ShowAsChoices.First(choice => choice.Value == CalendarTransparency.Free);
            }
            else
            {
                _startTime = "09:00";
                _endTime = "10:00";
                _startTimeInput = null;
                _endTimeInput = null;
                _endDate = _startDate;
                TimeZone.Reset(_services.TimeZones.LocalZoneId, null);
                SelectedShowAs = ShowAsChoices.First(choice => choice.Value == CalendarTransparency.Busy);
            }

            OnPropertyChanged(nameof(IsTimed));
            OnPropertyChanged(nameof(StartTime));
            OnPropertyChanged(nameof(EndTime));
            OnPropertyChanged(nameof(EndDate));
            Alarms.AllDayChanged();
            Recurrence.StartChanged();
            TimeChanged();
        }
    }

    /// <summary>計時的事件：顯示時刻與時區。</summary>
    public bool IsTimed => !_isAllDay;

    public string StartDateLabel => _text["Field.StartDate"];

    public string StartTimeLabel => _text["Field.StartTime"];

    public string EndDateLabel => CalendarEditingStrings.Get(_isAllDay ? "Field.EndDay" : "Field.EndDate");

    public string EndTimeLabel => _text["Field.EndTime"];

    public string TimeHint => _text["Field.TimeHint"];

    /// <summary>開始的日期；改變時結束一起移動，保持原來的長度。</summary>
    public DateTime? StartDate
    {
        get => _startDate;
        set => MoveStart(() => _startDate = value?.Date, nameof(StartDate));
    }

    /// <summary>開始的時刻（時:分）；改變時結束一起移動，保持原來的長度。</summary>
    public string StartTime
    {
        get => _startTime;
        set => MoveStart(
            () =>
            {
                _startTime = value ?? string.Empty;
                _startTimeInput = null;
            },
            nameof(StartTime));
    }

    /// <summary>
    /// 開始時刻的文字框中目前的文字（檢視在文字改變時設定）。文字框失去焦點時才成為 <see cref="StartTime"/>，在那之前的輸入也算修改：
    /// Esc 與離開編輯器時先確認捨棄，不會默默丟掉。沒有設定、或與 <see cref="StartTime"/> 相同時沒有還沒生效的輸入。
    /// </summary>
    public string? StartTimeInput
    {
        get => _startTimeInput;
        set
        {
            if (SetProperty(ref _startTimeInput, value))
            {
                OnPropertyChanged(nameof(IsDirty));
            }
        }
    }

    /// <summary>結束時刻的文字框中目前的文字；規則同 <see cref="StartTimeInput"/>。</summary>
    public string? EndTimeInput
    {
        get => _endTimeInput;
        set
        {
            if (SetProperty(ref _endTimeInput, value))
            {
                OnPropertyChanged(nameof(IsDirty));
            }
        }
    }

    /// <summary>結束的日期（全天的事件是包含的最後一天）。</summary>
    public DateTime? EndDate
    {
        get => _endDate;
        set
        {
            if (SetProperty(ref _endDate, value?.Date))
            {
                TimeChanged();
            }
        }
    }

    /// <summary>結束的時刻（時:分）。</summary>
    public string EndTime
    {
        get => _endTime;
        set
        {
            _endTimeInput = null;
            if (SetProperty(ref _endTime, value ?? string.Empty))
            {
                TimeChanged();
            }
        }
    }

    /// <summary>時間的問題（格式、結束早於開始）；沒有時為 <see langword="null"/>。</summary>
    public string? TimeError => Times(out string? error) is null ? error : null;

    /// <summary>計時的事件的時區。</summary>
    public CalendarTimeZonePickerViewModel TimeZone { get; }

    // ---- 重複、提醒、來賓、顯示為、行事曆 ----

    public CalendarRecurrenceEditorViewModel Recurrence { get; }

    public CalendarAlarmEditorViewModel Alarms { get; }

    public string GuestsLabel => _text["Field.Guests"];

    /// <summary>來賓的輸入：與撰寫的收件者相同的欄位與自動完成，只使用其中的收件者欄位。</summary>
    public RecipientFieldsViewModel GuestFields { get; }

    /// <summary>來賓的欄位。</summary>
    public RecipientFieldViewModel Guests => GuestFields.To;

    /// <summary>每位來賓與回覆狀態；新加入的來賓是尚未回覆。不是電子郵件位址的與會者也列出（保留不變）。</summary>
    public IReadOnlyList<CalendarGuestRow> GuestRows
    {
        get
        {
            List<CalendarGuestRow> rows = [];
            if (CanEditDetails)
            {
                foreach (RecipientToken token in Guests.Tokens)
                {
                    CalendarAttendee? known = _seen.Guests.FirstOrDefault(guest => guest.Person.Address.Length > 0 && AddressEquivalence.AreEquivalent(guest.Person.Address, token.Address));
                    rows.Add(Row(token.ShownText, known?.Participation ?? InviteParticipation.NeedsAction));
                }
            }
            else
            {
                rows.AddRange(_seen.Guests.Where(guest => guest.Person.Address.Length > 0).Select(guest => Row(PersonText(guest.Person), guest.Participation)));
            }

            rows.AddRange(_seen.Guests.Where(guest => guest.Person.Address.Length == 0).Select(guest => new CalendarGuestRow(CalendarEditingStrings.Format(
                "Guests.NonEmail",
                string.IsNullOrWhiteSpace(guest.Person.Name) ? CalendarEditingStrings.Get("Guests.Unnamed") : guest.Person.Name))));
            return rows;
        }
    }

    /// <summary>無效的來賓位址；沒有時為 <see langword="null"/>。</summary>
    public string? GuestsError
    {
        get
        {
            List<string> invalid = [.. Guests.Tokens.Where(token => token.Problem != RecipientTokenProblem.None).Select(token => token.Address)];
            return invalid.Count == 0 ? null : CalendarEditingStrings.Format("Guests.Invalid", string.Join(CalendarStrings.Get("Recurrence.ListSeparator"), invalid));
        }
    }

    public string ShowAsLabel => _text["Field.ShowAs"];

    public IReadOnlyList<CalendarEditorOption<CalendarTransparency>> ShowAsChoices { get; }

    public CalendarEditorOption<CalendarTransparency> SelectedShowAs
    {
        get => _showAs;
        set
        {
            if (value is not null && SetProperty(ref _showAs, value))
            {
                Touch();
            }
        }
    }

    public string CalendarLabel => _text["Field.Calendar"];

    /// <summary>可以建立事件的行事曆（只有新事件可以選）。</summary>
    public IReadOnlyList<CalendarEditorOption<CalendarInfo>> Calendars { get; }

    public CalendarEditorOption<CalendarInfo>? SelectedCalendar
    {
        get => _calendar;
        set
        {
            if (value is not null && IsNew && SetProperty(ref _calendar, value))
            {
                UpdateSuggestionAccounts();
                SaveCommand.NotifyCanExecuteChanged();
                Touch();
            }
        }
    }

    /// <summary>既有事件所在的行事曆（不能換行事曆）；找不到名稱時為 <see langword="null"/>。</summary>
    public string? CalendarText => IsNew ? null : _calendar?.Label;

    // ---- 動作與狀態 ----

    /// <summary>範圍的詢問（重複的事件儲存與刪除時）。</summary>
    public CalendarScopePromptViewModel ScopePrompt { get; }

    /// <summary>有尚未儲存的修改（包括時刻的文字框中還沒生效的輸入）。</summary>
    public bool IsDirty
    {
        get
        {
            if (Guests.InputText.Trim().Length > 0 || (IsNew && _calendar?.Value != _initialCalendar) || HasUnappliedTime)
            {
                return true;
            }

            bool timeChanged = !CurrentTimeInputs().Equals(_initialTime);
            return (timeChanged && TimeError is not null) || CalendarEventFieldsComparison.Differences(_seen, Build()).Count > 0;
        }
    }

    /// <summary>送出中。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SaveCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>結果或驗證的說明（就地顯示）；沒有時為 <see langword="null"/>。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>儲存會寄出邀請或更新給來賓（我是主辦人、有來賓、而且修改了來賓看得到的內容）。</summary>
    public bool SendsToGuests
    {
        get
        {
            if (!CanEditDetails)
            {
                return false;
            }

            CalendarEventFields changed = Build();
            return (changed.Guests.Count > 0 || _seen.Guests.Count > 0)
                && (IsNew || CalendarEventFieldsComparison.Differences(_seen, changed).Any(CalendarEventFieldsComparison.IsVisibleToGuests));
        }
    }

    /// <summary>「儲存」或有來賓時的「傳送」。</summary>
    public string SaveText => CalendarEditingStrings.Get(SendsToGuests ? "Action.Send" : "Action.Save");

    /// <summary>「傳送」的說明：來賓會收到邀請或更新；不寄送時為 <see langword="null"/>。</summary>
    public string? SaveHelp => SendsToGuests ? CalendarEditingStrings.Get(IsNew ? "Action.SendHelp.New" : "Action.SendHelp") : null;

    public string CloseText => _text["Action.Cancel"];

    public string CloseLabel => _text["Action.Close"];

    /// <summary>「刪除」或來賓的「從我的行事曆移除」。</summary>
    public string DeleteText => CalendarEditingStrings.Get(IsGuest ? "Action.Remove" : "Action.Delete");

    public bool CanDelete => !IsNew;

    public string ProposeNewTimeText => _text["Action.ProposeTime"];

    /// <summary>提供「提議新時間」（來賓，而且有入口）。</summary>
    public bool CanProposeNewTime => IsGuest && _services.ProposeNewTime is not null;

    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>關閉編輯器（有修改時先確認捨棄）。</summary>
    public IAsyncRelayCommand CloseCommand { get; }

    public IAsyncRelayCommand DeleteCommand { get; }

    public IAsyncRelayCommand ProposeNewTimeCommand { get; }

    /// <summary>最近一次由 Esc 開始的關閉；供呼叫端與測試等待。</summary>
    public Task CurrentClose { get; private set; } = Task.CompletedTask;

    /// <summary>編輯器已關閉。</summary>
    public bool IsClosed => _isClosed;

    private DateTimeOffset Now => _services.Time.GetUtcNow();

    /// <summary>計時的事件的時刻文字框中有與目前的值不同、還沒生效的輸入（主辦人才能改時間）。</summary>
    private bool HasUnappliedTime =>
        CanEditDetails && !_isAllDay && (Unapplied(_startTimeInput, _startTime) || Unapplied(_endTimeInput, _endTime));

    /// <summary>結果的說明：每個結果都有給使用者看的文字。</summary>
    /// <param name="outcome">結果。</param>
    /// <param name="deleted">是刪除（排入待送出的說明不同）。</param>
    public static string DescribeOutcome(CalendarEditOutcome outcome, bool deleted = false) =>
        CalendarEditingStrings.Get(outcome == CalendarEditOutcome.Queued && deleted ? "Outcome.Deleted" : "Outcome." + outcome);

    /// <summary>
    /// 離開編輯器（關閉、換事件、換檢視）：有修改時先確認「捨棄修改？」。傳回是否已關閉；使用者選擇繼續編輯時傳回 <see langword="false"/>。
    /// </summary>
    public async Task<bool> TryCloseAsync()
    {
        if (_isClosed)
        {
            return true;
        }

        ScopePrompt.Cancel();
        if (IsDirty)
        {
            ConfirmationResult answer = await _services.Confirmations.ConfirmAsync(new ConfirmationRequest(
                CalendarEditingStrings.Get("Discard.Title"),
                CalendarEditingStrings.Get("Discard.Message"),
                CalendarEditingStrings.Get("Discard.Primary"))
            {
                IsDestructive = true,
                CancelText = CalendarEditingStrings.Get("Discard.Cancel"),
            });
            if (answer.Choice != ConfirmationChoice.Primary)
            {
                return false;
            }
        }

        Close();
        return true;
    }

    /// <summary>
    /// Esc：依序關閉來賓的自動完成、範圍的詢問、時區的搜尋、自訂的重複；都沒有時關閉編輯器（有修改時先確認）。一律視為已處理。
    /// </summary>
    public bool HandleEscape()
    {
        if (GuestFields.HasOpenSuggestions)
        {
            GuestFields.CloseSuggestions();
        }
        else if (ScopePrompt.IsOpen)
        {
            ScopePrompt.Cancel();
        }
        else if (TimeZone.IsOpen)
        {
            TimeZone.IsOpen = false;
        }
        else if (!Recurrence.CloseCustom())
        {
            CurrentClose = CloseByEscapeAsync();
        }

        return true;
    }

    /// <summary>改成的值：看到的值加上使用者改過的欄位。時間有問題時沿用看到的時間（驗證會阻擋儲存）。</summary>
    public CalendarEventFields Build()
    {
        CalendarEventFields fields = _seen with
        {
            Transparency = _showAs.Value,
            Alarms = Alarms.Result,
        };
        if (!CanEditDetails)
        {
            return fields;
        }

        (CalendarTime Start, CalendarTime End, string? Zone)? times = Times(out _);
        return fields with
        {
            Summary = Text(_seen.Summary, _summary),
            Location = Text(_seen.Location, _location),
            Description = Text(_seen.Description, _description),
            Start = times?.Start ?? _seen.Start,
            End = times?.End ?? _seen.End,
            TimeZone = times is { } value ? value.Zone : _seen.TimeZone,
            Guests = GuestResult(),
            Recurrence = Recurrence.Result,
        };
    }

    internal static CalendarEventEditorViewModel ForEvent(CalendarEditorServices services, EditableCalendarEvent target, IReadOnlyList<CalendarInfo> calendars) =>
        new(services, target, target.Fields, calendars, target.Calendar);

    internal static CalendarEventEditorViewModel ForNew(
        CalendarEditorServices services,
        IReadOnlyList<CalendarInfo> calendars,
        CalendarId? calendar,
        CalendarTime? start,
        CalendarTime? end)
    {
        ICalendarTimeZones zones = services.TimeZones;
        string zone = zones.LocalZoneId;
        CalendarEventFields fields;
        if (start?.Date is { } day)
        {
            DateOnly last = end?.Date is { } until && until > day ? until : day.AddDays(1);
            fields = new CalendarEventFields
            {
                Start = CalendarTime.OnDate(day),
                End = CalendarTime.OnDate(last),
                Transparency = CalendarTransparency.Free,
            };
        }
        else
        {
            DateTime from = start switch
            {
                { Instant: { } instant } => zones.ToWall(instant, zone),
                { Floating: { } wall } => wall,
                _ => NextHalfHour(zones.ToWall(services.Time.GetUtcNow(), zone)),
            };
            DateTime to = end switch
            {
                { Instant: { } instant } => zones.ToWall(instant, zone),
                { Floating: { } wall } => wall,
                _ => from.AddHours(1),
            };
            fields = new CalendarEventFields
            {
                Start = CalendarTime.At(zones.ToInstant(from, zone)),
                End = CalendarTime.At(zones.ToInstant(to < from ? from.AddHours(1) : to, zone)),
                TimeZone = zone,
                Transparency = CalendarTransparency.Busy,
                Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
            };
        }

        return new(services, null, fields, calendars, calendar);
    }

    /// <summary>目前時間之後的下一個半小時（剛好是整點或半點時是再下一個）。</summary>
    private static DateTime NextHalfHour(DateTime wall) =>
        wall.Date.AddMinutes((Math.Floor(wall.TimeOfDay.TotalMinutes / 30) + 1) * 30);

    private static string TimeText(DateTime wall) => wall.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string Text(string seen, string current) =>
        CalendarEventFieldsComparison.SameText(seen, current) ? seen : CalendarEventFieldsComparison.NormalizeLineBreaks(current);

    private static CalendarGuestRow Row(string name, InviteParticipation participation) =>
        new(CalendarEditingStrings.Format("Guests.Status", name, CalendarDetailsViewModel.Participation(participation)));

    private static string PersonText(InvitePerson person) =>
        string.IsNullOrWhiteSpace(person.Name) ? person.Address : CalendarEditingStrings.Format("Guests.Person", person.Name, person.Address);

    private static bool Unapplied(string? input, string applied) =>
        input is not null && !string.Equals(input.Trim(), applied.Trim(), StringComparison.Ordinal);

    private static bool TryParseTime(string text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);

    /// <summary>時間在事件的時區中的牆上時間（無法辨識的時區以原文的位移）。</summary>
    private DateTime Wall(CalendarTime time, string? zoneId) => time switch
    {
        { Instant: { } instant } when zoneId is not null => _services.TimeZones.ToWall(instant, zoneId),
        { Instant: { } instant } => instant.DateTime,
        { Floating: { } wall } => wall,
        { Date: { } date } => date.ToDateTime(TimeOnly.MinValue),
        _ => default,
    };

    private TimeInputs CurrentTimeInputs() => new(_isAllDay, _startDate, _startTime.Trim(), _endDate, _endTime.Trim(), TimeZone.SelectedId, TimeZone.IsUnrecognized);

    /// <summary>
    /// 輸入的時間換成欄位的開始、結束與時區：沒有改變時就是看到的值；全天是日期（結束不含）；計時依時區換成確切的時刻，
    /// 無法辨識的時區以原文的位移保留原來的名稱，浮動的仍是浮動。有問題時傳回 <see langword="null"/> 並說明。
    /// </summary>
    private (CalendarTime Start, CalendarTime End, string? Zone)? Times(out string? error)
    {
        error = null;
        if (CurrentTimeInputs().Equals(_initialTime))
        {
            return (_seen.Start, _seen.End, _seen.TimeZone);
        }

        if (_startDate is not { } startDate || _endDate is not { } endDate)
        {
            error = CalendarEditingStrings.Get("Time.Error.Date");
            return null;
        }

        if (_isAllDay)
        {
            if (endDate < startDate)
            {
                error = CalendarEditingStrings.Get("Time.Error.EndDayBeforeStart");
                return null;
            }

            return (CalendarTime.OnDate(DateOnly.FromDateTime(startDate)), CalendarTime.OnDate(DateOnly.FromDateTime(endDate).AddDays(1)), null);
        }

        if (!TryParseTime(_startTime, out TimeSpan startTime) || !TryParseTime(_endTime, out TimeSpan endTime))
        {
            error = CalendarEditingStrings.Get("Time.Error.Format");
            return null;
        }

        DateTime from = startDate + startTime;
        DateTime to = endDate + endTime;
        (CalendarTime Start, CalendarTime End, string? Zone) result = TimeZone.SelectedId is { } zone
            ? (CalendarTime.At(_services.TimeZones.ToInstant(from, zone)), CalendarTime.At(_services.TimeZones.ToInstant(to, zone)), zone)
            : TimeZone.IsUnrecognized
            ? (CalendarTime.At(new DateTimeOffset(from, OriginalOffset(_seen.Start))), CalendarTime.At(new DateTimeOffset(to, OriginalOffset(_seen.End))), _seen.TimeZone)
            : (CalendarTime.FloatingAt(from), CalendarTime.FloatingAt(to), null);
        bool backwards = result.Start.Instant is { } a && result.End.Instant is { } b ? b < a : to < from;
        if (backwards)
        {
            error = CalendarEditingStrings.Get("Time.Error.EndBeforeStart");
            return null;
        }

        return result;
    }

    private TimeSpan OriginalOffset(CalendarTime time) => (time.Instant ?? _seen.Start.Instant)?.Offset ?? TimeSpan.Zero;

    /// <summary>開始的確切時刻（時區的位移、範圍的詢問用）；無法換算時為 <see langword="null"/>。</summary>
    private DateTimeOffset? StartInstant()
    {
        if (_startDate is not { } date)
        {
            return null;
        }

        TimeSpan time = !_isAllDay && TryParseTime(_startTime, out TimeSpan parsed) ? parsed : TimeSpan.Zero;
        string zone = TimeZone?.SelectedId ?? _services.TimeZones.LocalZoneId;
        return _services.TimeZones.ToInstant(date + time, zone);
    }

    /// <summary>重複的截止日期換成規則的截止：全天是日期，計時是那一天在事件的時區中的最後一秒。</summary>
    private CalendarTime UntilAt(DateOnly date)
    {
        DateTime last = date.ToDateTime(new TimeOnly(23, 59, 59));
        return _isAllDay ? CalendarTime.OnDate(date)
            : TimeZone.SelectedId is { } zone ? CalendarTime.At(_services.TimeZones.ToInstant(last, zone))
            : TimeZone.IsUnrecognized ? CalendarTime.At(new DateTimeOffset(last, OriginalOffset(_seen.Start)))
            : CalendarTime.FloatingAt(last);
    }

    private DateOnly UntilDate(CalendarTime until) => until switch
    {
        { Instant: { } instant } when TimeZone.SelectedId is { } zone => DateOnly.FromDateTime(_services.TimeZones.ToWall(instant, zone)),
        _ => CalendarRecurrenceRules.DateOf(until) ?? DateOnly.FromDateTime(Now.DateTime),
    };

    /// <summary>開始改變：結束一起移動，保持原來的長度（原來的時間有問題時不移動結束）。</summary>
    private void MoveStart(Action change, string property)
    {
        DateTime? beforeStart = WallStart();
        DateTime? beforeEnd = WallEnd();
        change();
        OnPropertyChanged(property);
        if (beforeStart is { } oldStart && beforeEnd is { } oldEnd && WallStart() is { } newStart)
        {
            DateTime moved = newStart + (oldEnd - oldStart);
            _endDate = moved.Date;
            if (!_isAllDay)
            {
                // 結束的文字框改顯示移動之後的時間，之前還沒生效的輸入不再適用
                _endTime = TimeText(moved);
                _endTimeInput = null;
            }

            OnPropertyChanged(nameof(EndDate));
            OnPropertyChanged(nameof(EndTime));
        }

        Recurrence.StartChanged();
        TimeChanged();
    }

    private DateTime? WallStart() =>
        _startDate is { } date && (_isAllDay || TryParseTime(_startTime, out _)) ? date + (_isAllDay ? TimeSpan.Zero : Parse(_startTime)) : null;

    private DateTime? WallEnd() =>
        _endDate is { } date && (_isAllDay || TryParseTime(_endTime, out _)) ? date + (_isAllDay ? TimeSpan.Zero : Parse(_endTime)) : null;

    private static TimeSpan Parse(string text) => TryParseTime(text, out TimeSpan time) ? time : TimeSpan.Zero;

    private void TimeChanged()
    {
        OnPropertyChanged(nameof(TimeError));
        OnPropertyChanged(nameof(EndDateLabel));
        TimeZone.Refresh();
        Touch();
    }

    /// <summary>
    /// 改成的來賓：以看到的來賓為基礎（保留角色、回覆狀態與不是電子郵件位址的與會者），去掉被移除的、加上新的（必要的與會者、尚未回覆）；
    /// 集合沒有改變時就是看到的來賓。無效的位址不在其中（驗證會阻擋儲存）。
    /// </summary>
    private IReadOnlyList<CalendarAttendee> GuestResult()
    {
        List<RecipientToken> tokens = [.. Guests.Tokens.Where(token => token.Problem == RecipientTokenProblem.None)];
        List<CalendarAttendee> result = [.. _seen.Guests.Where(guest =>
            guest.Person.Address.Length == 0 || tokens.Exists(token => AddressEquivalence.AreEquivalent(token.Address, guest.Person.Address)))];
        foreach (RecipientToken token in tokens)
        {
            if (!_seen.Guests.Any(guest => guest.Person.Address.Length > 0 && AddressEquivalence.AreEquivalent(guest.Person.Address, token.Address)))
            {
                result.Add(new CalendarAttendee(new InvitePerson(token.DisplayName, token.Address), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction));
            }
        }

        return result.Count == _seen.Guests.Count && CalendarEventFieldsComparison.SameGuests(result, _seen.Guests) ? _seen.Guests : result;
    }

    private void UpdateSuggestionAccounts() =>
        GuestFields.SuggestionAccounts = _calendar is { } calendar ? [calendar.Value.Account] : [];

    /// <summary>欄位改變：重新計算修改、按鈕的文字；清除上一次的結果說明。</summary>
    private void Touch()
    {
        if (!_showErrors)
        {
            Problem = null;
        }

        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(SendsToGuests));
        OnPropertyChanged(nameof(SaveText));
        OnPropertyChanged(nameof(SaveHelp));
    }

    /// <summary>第一個驗證的問題；沒有時為 <see langword="null"/>。</summary>
    private string? FirstError() => CanEditDetails ? TimeError ?? GuestsError ?? Alarms.Error : Alarms.Error;

    /// <summary>開始的日期在事件的時區中改變了（範圍的詢問用）。</summary>
    private bool DateChanged(CalendarEventFields changed) =>
        CalendarEventFieldsComparison.SameTime(_seen.Start, changed.Start) is false
        && DateIn(_seen.Start, _seen.TimeZone) != DateIn(changed.Start, changed.TimeZone);

    private DateOnly? DateIn(CalendarTime time, string? zone) =>
        time.Instant is { } instant && zone is not null && _services.TimeZones.Find(zone, instant) is not null
            ? DateOnly.FromDateTime(_services.TimeZones.ToWall(instant, zone))
            : CalendarRecurrenceRules.DateOf(time);

    private async Task SaveAsync()
    {
        if (_isBusy || _isClosed)
        {
            return;
        }

        Guests.CommitInput();
        _showErrors = true;
        try
        {
            if (FirstError() is { } error)
            {
                Problem = error;
                return;
            }

            CalendarEventFields changed = Build();
            if (_event is null)
            {
                if (_calendar is not { } calendar)
                {
                    Problem = CalendarEditingStrings.Get("Notice.NoCalendars");
                    return;
                }

                await RunAsync(() => _services.Editing.CreateAsync(new CalendarCreateRequest(calendar.Value.Id, changed)), deleted: false);
                return;
            }

            IReadOnlyList<CalendarEditField> differences = CalendarEventFieldsComparison.Differences(_seen, changed);
            if (differences.Count == 0)
            {
                Close();
                return;
            }

            CalendarEditScope scope = CalendarEditScope.AllOccurrences;
            if (_event.IsRecurring)
            {
                CalendarScopeChoice choice = CalendarScopeChoices.ForSave(
                    _event,
                    differences.Contains(CalendarEditField.Recurrence),
                    DateChanged(changed),
                    differences.Contains(CalendarEditField.Time));
                if (await ScopePrompt.AskAsync(CalendarEditingStrings.Get("Scope.SaveTitle"), choice, SaveText, SaveHelp) is not { } chosen)
                {
                    return;
                }

                scope = chosen;
            }

            await RunAsync(() => _services.Editing.UpdateAsync(new CalendarUpdateRequest(_event.Resource, _event.Occurrence, scope, _seen, changed)), deleted: false);
        }
        finally
        {
            _showErrors = false;
        }
    }

    private async Task DeleteAsync()
    {
        if (_event is null || _isBusy || _isClosed)
        {
            return;
        }

        bool hasGuests = CanEditDetails && _seen.Guests.Count > 0;
        CalendarEditScope scope = CalendarEditScope.AllOccurrences;
        if (IsGuest)
        {
            if (!await ConfirmAsync("Remove.Title", "Remove.Message", "Remove.Primary"))
            {
                return;
            }
        }
        else if (_event.IsRecurring)
        {
            if (await ScopePrompt.AskAsync(
                CalendarEditingStrings.Get("Scope.DeleteTitle"),
                CalendarScopeChoices.ForDelete(_event),
                CalendarEditingStrings.Get("Action.Delete"),
                hasGuests ? CalendarEditingStrings.Get("Scope.GuestsCancel") : null,
                isDestructive: true) is not { } chosen)
            {
                return;
            }

            scope = chosen;
        }
        else if (!await ConfirmAsync("Delete.Title", hasGuests ? "Delete.MessageGuests" : "Delete.Message", "Delete.Primary"))
        {
            return;
        }

        await RunAsync(() => _services.Editing.DeleteAsync(new CalendarDeleteRequest(_event.Resource, _event.Occurrence, scope, _seen)), deleted: true);
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary)
    {
        ConfirmationResult answer = await _services.Confirmations.ConfirmAsync(new ConfirmationRequest(
            CalendarEditingStrings.Get(title),
            CalendarEditingStrings.Get(message),
            CalendarEditingStrings.Get(primary))
        {
            IsDestructive = true,
        });
        return answer.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>送出並處理結果：排入時通知呼叫端並關閉，沒有任何改變時關閉，其他結果就地說明。</summary>
    private async Task RunAsync(Func<Task<CalendarEventEditResult>> action, bool deleted)
    {
        IsBusy = true;
        Problem = null;
        CalendarEventEditResult result;
        try
        {
            result = await action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            Problem = CalendarEditingStrings.Get("Error.Failed");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        string text = DescribeOutcome(result.Outcome, deleted);
        switch (result.Outcome)
        {
            case CalendarEditOutcome.Queued:
                _services.ShowNotice?.Invoke(text);
                Saved?.Invoke(this, new CalendarEventSavedEventArgs(result, deleted));
                Close();
                break;
            case CalendarEditOutcome.NoChange:
                _services.ShowNotice?.Invoke(text);
                Close();
                break;
            default:
                Problem = text;
                break;
        }
    }

    private async Task ProposeNewTimeAsync()
    {
        if (_event is not null && _services.ProposeNewTime is { } propose)
        {
            await propose(_event);
        }
    }

    private async Task CloseByEscapeAsync()
    {
        try
        {
            await TryCloseAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private void Close()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        ScopePrompt.Cancel();
        OnPropertyChanged(nameof(IsClosed));
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>時間的輸入（比較是否改變）。</summary>
    private readonly record struct TimeInputs(bool AllDay, DateTime? StartDate, string StartTime, DateTime? EndDate, string EndTime, string? ZoneId, bool Unrecognized);
}
