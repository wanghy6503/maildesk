using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>重複的選擇器的一個選項。</summary>
public enum CalendarRecurrenceChoiceKind
{
    None,
    Daily,
    Weekly,
    Monthly,
    Yearly,

    /// <summary>目前的規則不是上面的任何一個（例如有間隔、星期或結束），以它的摘要顯示。</summary>
    Current,

    /// <summary>開啟自訂的規則。</summary>
    Custom,
}

/// <summary>重複的選擇器的一個選項。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Label">顯示的文字。</param>
public sealed record CalendarRecurrenceChoice(CalendarRecurrenceChoiceKind Kind, string Label);

/// <summary>選擇器中一個有名稱的值（頻率、每月的選項、月份、結束的方式、行事曆、顯示為）。</summary>
/// <typeparam name="T">值的型別。</typeparam>
/// <param name="Value">值。</param>
/// <param name="Label">顯示的文字。</param>
public sealed record CalendarEditorOption<T>(T Value, string Label);

/// <summary>每月或每年重複的方式。</summary>
public enum CalendarMonthlyMode
{
    /// <summary>某一天（或最後一天）。</summary>
    MonthDay,

    /// <summary>第幾個星期幾。</summary>
    NthWeekday,
}

/// <summary>重複的結束方式。</summary>
public enum CalendarRecurrenceEnd
{
    Never,
    Count,
    Until,
}

/// <summary>每週重複的一個星期。</summary>
public sealed class CalendarWeekdayChoice : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    internal CalendarWeekdayChoice(DayOfWeek day, CultureInfo culture, Action changed)
    {
        Day = day;
        Label = culture.DateTimeFormat.GetDayName(day);
        ShortLabel = culture.DateTimeFormat.GetShortestDayName(day);
        _changed = changed;
    }

    public DayOfWeek Day { get; }

    /// <summary>星期的全名；也是自動化名稱。</summary>
    public string Label { get; }

    /// <summary>星期的簡稱。</summary>
    public string ShortLabel { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                _changed();
            }
        }
    }

    internal void Set(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>
/// 重複規則的選擇器：不重複、每天、每週、每月、每年（依開始日期），以及自訂（頻率、間隔、每週的星期、每月或每年的某日或第幾個星期幾、
/// 每年的月份、結束）。規則只在使用者選擇另一個選項、或在自訂中按下「套用」時改變；沒有改變時 <see cref="Result"/> 就是看到的規則，
/// 編輯服務不改寫它。規則不能以介面表示時唯讀顯示摘要與原文；例外（只修改這一次）與來賓不能改變規則。
/// </summary>
public sealed class CalendarRecurrenceEditorViewModel : ObservableObject
{
    private readonly StringTable _text = CalendarEditingStrings.Table;
    private readonly CalendarRecurrenceRule? _seen;
    private readonly Func<DateOnly> _start;
    private readonly Func<DateOnly, CalendarTime> _untilAt;
    private readonly Func<CalendarTime, DateOnly> _untilDate;
    private readonly string? _rawText;
    private CalendarRecurrenceRule? _result;
    private DateOnly _lastStart;
    private IReadOnlyList<CalendarRecurrenceChoice> _choices = [];
    private CalendarRecurrenceChoice? _selectedChoice;
    private bool _isEnabled;
    private string? _lockedReason;

    // 自訂規則的草稿
    private bool _isCustomOpen;
    private CalendarEditorOption<CalendarFrequency> _frequency = null!;
    private string _intervalText = "1";
    private IReadOnlyList<CalendarWeekdayChoice> _weekdays = [];
    private IReadOnlyList<CalendarEditorOption<CalendarMonthlyMode>> _monthlyOptions = [];
    private CalendarEditorOption<CalendarMonthlyMode>? _monthlyOption;
    private bool _optionsAreYearly;
    private int _draftMonthDay;
    private CalendarNthWeekday _draftNth;
    private CalendarEditorOption<int>? _month;
    private CalendarEditorOption<CalendarRecurrenceEnd> _end = null!;
    private string _countText = "10";
    private DateTime? _untilDateValue;
    private CalendarTime? _loadedUntil;

    /// <param name="seen">看到的規則；不重複或不能表示時為 <see langword="null"/>。</param>
    /// <param name="editable">規則可以以介面表示。</param>
    /// <param name="rawText">不能表示的規則的原文（多個規則以換行分隔）；其他情形為 <see langword="null"/>。</param>
    /// <param name="start">目前的開始日期（事件的時區中）。</param>
    /// <param name="untilAt">截止日期換成規則的截止（全天是日期，計時是那一天的最後一刻）。</param>
    /// <param name="untilDate">規則的截止換成日期。</param>
    internal CalendarRecurrenceEditorViewModel(
        CalendarRecurrenceRule? seen,
        bool editable,
        string? rawText,
        Func<DateOnly> start,
        Func<DateOnly, CalendarTime> untilAt,
        Func<CalendarTime, DateOnly> untilDate)
    {
        _seen = seen;
        _result = seen;
        _start = start;
        _untilAt = untilAt;
        _untilDate = untilDate;
        IsUnrepresentable = !editable;
        _rawText = editable ? null : rawText;
        _isEnabled = editable;
        ApplyCustomCommand = new RelayCommand(ApplyCustom);
        CancelCustomCommand = new RelayCommand(CancelCustom);
        Frequencies =
        [
            new(CalendarFrequency.Daily, CalendarEditingStrings.Get("Recurrence.Unit.Daily")),
            new(CalendarFrequency.Weekly, CalendarEditingStrings.Get("Recurrence.Unit.Weekly")),
            new(CalendarFrequency.Monthly, CalendarEditingStrings.Get("Recurrence.Unit.Monthly")),
            new(CalendarFrequency.Yearly, CalendarEditingStrings.Get("Recurrence.Unit.Yearly")),
        ];
        Ends =
        [
            new(CalendarRecurrenceEnd.Never, CalendarEditingStrings.Get("Recurrence.End.Never")),
            new(CalendarRecurrenceEnd.Count, CalendarEditingStrings.Get("Recurrence.End.Count")),
            new(CalendarRecurrenceEnd.Until, CalendarEditingStrings.Get("Recurrence.End.Until")),
        ];
        CultureInfo culture = CultureInfo.CurrentCulture;
        Months = [.. Enumerable.Range(1, 12).Select(month => new CalendarEditorOption<int>(month, culture.DateTimeFormat.GetMonthName(month)))];
        _lastStart = start();
        Rebuild();
    }

    /// <summary>規則改變了（使用者確定了另一個規則）。</summary>
    public event EventHandler? Changed;

    /// <summary>改成的規則：沒有改變時就是看到的規則（同一個執行個體）。</summary>
    public CalendarRecurrenceRule? Result => _result;

    /// <summary>使用者確定了與看到的規則不同的規則。</summary>
    public bool IsChanged => !ReferenceEquals(_result, _seen);

    /// <summary>規則不能以介面表示：唯讀顯示，儲存其他欄位時逐字保留。</summary>
    public bool IsUnrepresentable { get; }

    /// <summary>顯示選擇器（規則可以表示）；不能表示時只顯示摘要與原文。</summary>
    public bool IsPickerVisible => !IsUnrepresentable;

    /// <summary>選擇器可以使用。</summary>
    public bool IsEnabled => _isEnabled && !IsUnrepresentable;

    /// <summary>選擇器停用的原因（例外、規則不能表示）；可以使用或沒有說明時為 <see langword="null"/>。</summary>
    public string? Explanation => IsUnrepresentable ? CalendarEditingStrings.Get("Recurrence.ReadOnly") : _lockedReason;

    /// <summary>不能表示的規則的摘要；其他情形為 <see langword="null"/>。</summary>
    public string? ReadOnlySummary => IsUnrepresentable
        ? CalendarRecurrenceText.Describe(_rawText is { } raw && !raw.Contains('\n', StringComparison.Ordinal) ? raw : null, _start(), CultureInfo.CurrentCulture)
        : null;

    /// <summary>不能表示的規則的原文，例如「規則：FREQ=MONTHLY;BYSETPOS=-1;BYDAY=MO,TU」；其他情形為 <see langword="null"/>。</summary>
    public string? RawText => IsUnrepresentable && !string.IsNullOrWhiteSpace(_rawText)
        ? CalendarEditingStrings.Format("Recurrence.RawRule", _rawText.Replace("\n", CalendarStrings.Get("Recurrence.ListSeparator"), StringComparison.Ordinal))
        : null;

    /// <summary>目前規則的摘要；不重複時為 <see langword="null"/>。</summary>
    public string? Summary => _result is { } rule ? Describe(rule) : null;

    public string Label => _text["Field.Recurrence"];

    public IReadOnlyList<CalendarRecurrenceChoice> Choices => _choices;

    /// <summary>選擇器的選項：選擇預設的選項時規則立即改變，選擇自訂時開啟自訂的規則。</summary>
    public CalendarRecurrenceChoice? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedChoice) || !IsEnabled)
            {
                return;
            }

            _selectedChoice = value;
            OnPropertyChanged();
            switch (value.Kind)
            {
                case CalendarRecurrenceChoiceKind.Custom:
                    OpenCustom();
                    break;
                case CalendarRecurrenceChoiceKind.Current:
                    break;
                default:
                    Commit(Preset(value.Kind));
                    break;
            }
        }
    }

    // ---- 自訂的規則 ----

    /// <summary>自訂的規則開啟中。</summary>
    public bool IsCustomOpen
    {
        get => _isCustomOpen;
        private set => SetProperty(ref _isCustomOpen, value);
    }

    public string CustomTitle => _text["Recurrence.CustomTitle"];

    public IReadOnlyList<CalendarEditorOption<CalendarFrequency>> Frequencies { get; }

    public CalendarEditorOption<CalendarFrequency> SelectedFrequency
    {
        get => _frequency;
        set
        {
            if (value is not null && SetProperty(ref _frequency, value))
            {
                DraftChanged();
            }
        }
    }

    public string IntervalLabel => _text["Recurrence.Interval"];

    public string IntervalText
    {
        get => _intervalText;
        set
        {
            if (SetProperty(ref _intervalText, value ?? string.Empty))
            {
                DraftChanged();
            }
        }
    }

    public string FrequencyLabel => _text["Recurrence.Frequency"];

    public bool IsWeekly => _frequency.Value == CalendarFrequency.Weekly;

    public bool IsMonthlyOrYearly => _frequency.Value is CalendarFrequency.Monthly or CalendarFrequency.Yearly;

    public bool IsYearly => _frequency.Value == CalendarFrequency.Yearly;

    public string WeekdaysLabel => _text["Recurrence.Weekdays"];

    /// <summary>每週的星期，依介面語言的一週的第一天排列。</summary>
    public IReadOnlyList<CalendarWeekdayChoice> Weekdays => _weekdays;

    public string MonthlyLabel => _text["Recurrence.MonthlyOn"];

    /// <summary>每月或每年的兩個選項：某一天、第幾個星期幾（依開始日期，或載入的規則的值）。</summary>
    public IReadOnlyList<CalendarEditorOption<CalendarMonthlyMode>> MonthlyOptions => _monthlyOptions;

    public CalendarEditorOption<CalendarMonthlyMode>? SelectedMonthlyOption
    {
        get => _monthlyOption;
        set
        {
            if (value is not null && SetProperty(ref _monthlyOption, value))
            {
                DraftChanged();
            }
        }
    }

    public string MonthLabel => _text["Recurrence.Month"];

    public IReadOnlyList<CalendarEditorOption<int>> Months { get; }

    public CalendarEditorOption<int>? SelectedMonth
    {
        get => _month;
        set
        {
            if (value is not null && SetProperty(ref _month, value))
            {
                RebuildMonthlyOptions();
                DraftChanged();
            }
        }
    }

    public string EndLabel => _text["Recurrence.End"];

    public IReadOnlyList<CalendarEditorOption<CalendarRecurrenceEnd>> Ends { get; }

    public CalendarEditorOption<CalendarRecurrenceEnd> SelectedEnd
    {
        get => _end;
        set
        {
            if (value is not null && SetProperty(ref _end, value))
            {
                DraftChanged();
            }
        }
    }

    public bool EndsAfterCount => _end.Value == CalendarRecurrenceEnd.Count;

    public bool EndsOnDate => _end.Value == CalendarRecurrenceEnd.Until;

    public string CountLabel => _text["Recurrence.CountField"];

    public string CountText
    {
        get => _countText;
        set
        {
            if (SetProperty(ref _countText, value ?? string.Empty))
            {
                DraftChanged();
            }
        }
    }

    public string UntilLabel => _text["Recurrence.UntilField"];

    /// <summary>截止日期（包含）。</summary>
    public DateTime? UntilDate
    {
        get => _untilDateValue;
        set
        {
            if (SetProperty(ref _untilDateValue, value))
            {
                DraftChanged();
            }
        }
    }

    /// <summary>草稿的問題；沒有時為 <see langword="null"/>。</summary>
    public string? CustomError => Draft(out string? error) is null ? error : null;

    public string ApplyText => _text["Recurrence.Apply"];

    public string CancelText => _text["Action.Cancel"];

    /// <summary>以草稿取代規則並關閉自訂；草稿有問題時不做任何事。</summary>
    public IRelayCommand ApplyCustomCommand { get; }

    /// <summary>關閉自訂，規則不變。</summary>
    public IRelayCommand CancelCustomCommand { get; }

    /// <summary>停用選擇器並說明原因（例外、來賓）；<paramref name="reason"/> 為 <see langword="null"/> 時不說明。</summary>
    internal void Lock(string? reason)
    {
        _isEnabled = false;
        _lockedReason = reason;
        IsCustomOpen = false;
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(Explanation));
    }

    /// <summary>
    /// 開始日期改變之後重新產生選項的文字（每週的星期、每月的某日等由開始日期決定）。這次編輯中確定的規則與開著的自訂草稿中
    /// 由舊的開始日期決定的值跟著新的開始日期改（使用者明確選的值保留）；看到的規則不改，整個系列移到其他日期時由編輯服務輪轉。
    /// </summary>
    internal void StartChanged()
    {
        DateOnly previous = _lastStart;
        DateOnly start = _start();
        _lastStart = start;
        if (!IsUnrepresentable)
        {
            bool changed = false;
            if (previous != start)
            {
                changed = FollowStart(previous, start);
            }

            Rebuild();
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        OnPropertyChanged(nameof(ReadOnlySummary));
    }

    /// <summary>關閉自訂（Esc）；沒有開啟時傳回 <see langword="false"/>。</summary>
    internal bool CloseCustom()
    {
        if (!IsCustomOpen)
        {
            return false;
        }

        CancelCustom();
        return true;
    }

    private static CalendarRecurrenceRule? Preset(CalendarRecurrenceChoiceKind kind) => kind switch
    {
        CalendarRecurrenceChoiceKind.Daily => new CalendarRecurrenceRule { Frequency = CalendarFrequency.Daily },
        CalendarRecurrenceChoiceKind.Weekly => new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly },
        CalendarRecurrenceChoiceKind.Monthly => new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly },
        CalendarRecurrenceChoiceKind.Yearly => new CalendarRecurrenceRule { Frequency = CalendarFrequency.Yearly },
        _ => null,
    };

    /// <summary>
    /// 開始日期改了：這次編輯中確定的規則（不是看到的規則）與開著的自訂草稿中由舊的開始日期決定的值換成新的開始日期的值。
    /// 傳回規則是否改變。
    /// </summary>
    private bool FollowStart(DateOnly previous, DateOnly start)
    {
        if (IsCustomOpen)
        {
            if (_weekdays.Where(day => day.IsChecked).Select(day => day.Day).ToList() is [var only] && only == previous.DayOfWeek)
            {
                foreach (CalendarWeekdayChoice day in _weekdays)
                {
                    day.Set(day.Day == start.DayOfWeek);
                }
            }

            _draftMonthDay = _draftMonthDay == previous.Day ? start.Day : _draftMonthDay;
            _draftNth = _draftNth == CalendarRecurrenceRules.NthOf(previous) ? CalendarRecurrenceRules.NthOf(start) : _draftNth;
            _month = _month?.Value == previous.Month ? Months.First(option => option.Value == start.Month) : _month;
            RebuildMonthlyOptions();
            OnPropertyChanged(nameof(SelectedMonth));
            DraftChanged();
        }

        if (!IsChanged || _result is not { } rule)
        {
            return false;
        }

        CalendarRecurrenceRule followed = CalendarRecurrenceRules.Follow(rule, previous, start);
        if (followed == rule)
        {
            return false;
        }

        // 跟著改之後與看到的規則意思相同時用回看到的規則，不算改了規則
        _result = CalendarRecurrenceRules.Equivalent(followed, _seen, start) ? _seen : followed;
        return true;
    }

    private string Describe(CalendarRecurrenceRule rule) =>
        CalendarRecurrenceText.Describe(CalendarRecurrenceRules.ToRuleText(rule), _start(), CultureInfo.CurrentCulture);

    /// <summary>規則確定為 <paramref name="rule"/>：與看到的規則意思相同時保留看到的規則。</summary>
    private void Commit(CalendarRecurrenceRule? rule)
    {
        DateOnly start = _start();
        CalendarRecurrenceRule? result = CalendarRecurrenceRules.Equivalent(rule, _seen, start) ? _seen
            : CalendarRecurrenceRules.Equivalent(rule, _result, start) ? _result
            : rule;
        bool changed = !ReferenceEquals(result, _result);
        _result = result;
        Rebuild();
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>依目前的規則與開始日期重建選項並選取對應的那一個。</summary>
    private void Rebuild()
    {
        DateOnly start = _start();
        List<CalendarRecurrenceChoice> choices = [new(CalendarRecurrenceChoiceKind.None, CalendarEditingStrings.Get("Recurrence.None"))];
        foreach (CalendarRecurrenceChoiceKind kind in new[] { CalendarRecurrenceChoiceKind.Daily, CalendarRecurrenceChoiceKind.Weekly, CalendarRecurrenceChoiceKind.Monthly, CalendarRecurrenceChoiceKind.Yearly })
        {
            choices.Add(new(kind, Describe(Preset(kind)!)));
        }

        CalendarRecurrenceChoiceKind selected = _result is null ? CalendarRecurrenceChoiceKind.None : CalendarRecurrenceChoiceKind.Current;
        if (_result is { } rule)
        {
            foreach (CalendarRecurrenceChoiceKind kind in new[] { CalendarRecurrenceChoiceKind.Daily, CalendarRecurrenceChoiceKind.Weekly, CalendarRecurrenceChoiceKind.Monthly, CalendarRecurrenceChoiceKind.Yearly })
            {
                if (CalendarRecurrenceRules.Equivalent(rule, Preset(kind), start))
                {
                    selected = kind;
                }
            }

            if (selected == CalendarRecurrenceChoiceKind.Current)
            {
                choices.Add(new(CalendarRecurrenceChoiceKind.Current, Describe(rule)));
            }
        }

        choices.Add(new(CalendarRecurrenceChoiceKind.Custom, CalendarEditingStrings.Get("Recurrence.Custom")));
        _choices = choices;
        _selectedChoice = choices.First(choice => choice.Kind == selected);
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(SelectedChoice));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsChanged));
    }

    /// <summary>以目前的規則（不重複時是每週）開啟自訂的草稿。</summary>
    private void OpenCustom()
    {
        DateOnly start = _start();
        CalendarRecurrenceRule rule = CalendarRecurrenceRules.Normalize(_result ?? new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly }, start);
        _frequency = Frequencies.First(option => option.Value == rule.Frequency);
        _intervalText = rule.Interval.ToString(CultureInfo.CurrentCulture);
        CultureInfo culture = CultureInfo.CurrentCulture;
        DayOfWeek first = culture.DateTimeFormat.FirstDayOfWeek;
        _weekdays = [.. Enumerable.Range(0, 7).Select(offset => new CalendarWeekdayChoice((DayOfWeek)(((int)first + offset) % 7), culture, DraftChanged))];
        CalendarWeekdays days = rule.Frequency == CalendarFrequency.Weekly ? rule.Weekdays : CalendarRecurrenceRules.Flag(start.DayOfWeek);
        foreach (CalendarWeekdayChoice day in _weekdays)
        {
            day.Set(days.HasFlag(CalendarRecurrenceRules.Flag(day.Day)));
        }

        _draftMonthDay = rule.MonthDay ?? start.Day;
        _draftNth = rule.NthWeekday ?? CalendarRecurrenceRules.NthOf(start);
        _month = Months.First(option => option.Value == (rule.Month ?? start.Month));
        RebuildMonthlyOptions();
        _monthlyOption = _monthlyOptions.First(option => option.Value == (rule.NthWeekday is null ? CalendarMonthlyMode.MonthDay : CalendarMonthlyMode.NthWeekday));
        _end = Ends.First(option => option.Value == (rule.Count is not null ? CalendarRecurrenceEnd.Count : rule.Until is not null ? CalendarRecurrenceEnd.Until : CalendarRecurrenceEnd.Never));
        _countText = (rule.Count ?? 10).ToString(CultureInfo.CurrentCulture);
        _loadedUntil = rule.Until;
        _untilDateValue = (rule.Until is { } until ? _untilDate(until) : start.AddMonths(3)).ToDateTime(TimeOnly.MinValue);
        IsCustomOpen = true;
        OnPropertyChanged(string.Empty);
    }

    private void RebuildMonthlyOptions()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        string ordinal = CalendarStrings.Get(_draftNth.Ordinal == -1 ? "Recurrence.Ordinal.Last" : "Recurrence.Ordinal." + _draftNth.Ordinal.ToString(CultureInfo.InvariantCulture));
        string day = culture.DateTimeFormat.GetDayName(_draftNth.Day);
        bool yearly = _frequency?.Value == CalendarFrequency.Yearly;
        string month = _month?.Label ?? string.Empty;
        string monthDay = (yearly, _draftMonthDay) switch
        {
            (true, -1) => CalendarEditingStrings.Format("Recurrence.Option.YearLastDay", month),
            (true, _) => CalendarEditingStrings.Format("Recurrence.Option.YearDay", month, _draftMonthDay),
            (false, -1) => CalendarEditingStrings.Get("Recurrence.Option.LastDay"),
            _ => CalendarEditingStrings.Format("Recurrence.Option.MonthDay", _draftMonthDay),
        };
        string nth = yearly
            ? CalendarEditingStrings.Format("Recurrence.Option.YearNthWeekday", month, ordinal, day)
            : CalendarEditingStrings.Format("Recurrence.Option.NthWeekday", ordinal, day);
        CalendarMonthlyMode? selected = _monthlyOption?.Value;
        _optionsAreYearly = yearly;
        _monthlyOptions =
        [
            new(CalendarMonthlyMode.MonthDay, monthDay),
            new(CalendarMonthlyMode.NthWeekday, nth),
        ];
        _monthlyOption = selected is { } mode ? _monthlyOptions.First(option => option.Value == mode) : null;
        OnPropertyChanged(nameof(MonthlyOptions));
        OnPropertyChanged(nameof(SelectedMonthlyOption));
    }

    private void DraftChanged()
    {
        // 每月與每年的選項文字不同（每年要帶月份）
        if (_frequency is not null && _optionsAreYearly != (_frequency.Value == CalendarFrequency.Yearly))
        {
            RebuildMonthlyOptions();
        }

        OnPropertyChanged(nameof(IsWeekly));
        OnPropertyChanged(nameof(IsMonthlyOrYearly));
        OnPropertyChanged(nameof(IsYearly));
        OnPropertyChanged(nameof(EndsAfterCount));
        OnPropertyChanged(nameof(EndsOnDate));
        OnPropertyChanged(nameof(CustomError));
    }

    /// <summary>草稿換成規則；有問題時傳回 <see langword="null"/> 並說明。</summary>
    private CalendarRecurrenceRule? Draft(out string? error)
    {
        error = null;
        if (!IsCustomOpen)
        {
            return null;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        if (!int.TryParse(_intervalText.Trim(), NumberStyles.None, culture, out int interval) || interval is < 1 or > 999)
        {
            error = CalendarEditingStrings.Get("Recurrence.IntervalError");
            return null;
        }

        var rule = new CalendarRecurrenceRule { Frequency = _frequency.Value, Interval = interval };
        DateOnly start = _start();
        switch (_frequency.Value)
        {
            case CalendarFrequency.Weekly:
                CalendarWeekdays days = _weekdays.Where(day => day.IsChecked).Aggregate(CalendarWeekdays.None, (all, day) => all | CalendarRecurrenceRules.Flag(day.Day));
                rule = rule with { Weekdays = days == CalendarWeekdays.None ? CalendarRecurrenceRules.Flag(start.DayOfWeek) : days };
                break;
            case CalendarFrequency.Monthly or CalendarFrequency.Yearly:
                rule = _monthlyOption?.Value == CalendarMonthlyMode.NthWeekday ? rule with { NthWeekday = _draftNth } : rule with { MonthDay = _draftMonthDay };
                if (_frequency.Value == CalendarFrequency.Yearly)
                {
                    rule = rule with { Month = _month?.Value ?? start.Month };
                }

                break;
        }

        switch (_end.Value)
        {
            case CalendarRecurrenceEnd.Count:
                if (!int.TryParse(_countText.Trim(), NumberStyles.None, culture, out int count) || count is < 1 or > 999)
                {
                    error = CalendarEditingStrings.Get("Recurrence.CountError");
                    return null;
                }

                rule = rule with { Count = count };
                break;
            case CalendarRecurrenceEnd.Until:
                if (_untilDateValue is not { } until || DateOnly.FromDateTime(until) < start)
                {
                    error = CalendarEditingStrings.Get("Recurrence.UntilError");
                    return null;
                }

                // 截止日期沒有改變時保留原來的截止（伺服器常寫成最後一次的開始），不換成那一天的最後一刻
                DateOnly date = DateOnly.FromDateTime(until);
                rule = rule with { Until = _loadedUntil is { } loaded && _untilDate(loaded) == date ? loaded : _untilAt(date) };
                break;
        }

        return rule;
    }

    private void ApplyCustom()
    {
        if (Draft(out _) is not { } rule)
        {
            OnPropertyChanged(nameof(CustomError));
            return;
        }

        IsCustomOpen = false;
        Commit(rule);
    }

    private void CancelCustom()
    {
        IsCustomOpen = false;
        Rebuild();
    }
}
