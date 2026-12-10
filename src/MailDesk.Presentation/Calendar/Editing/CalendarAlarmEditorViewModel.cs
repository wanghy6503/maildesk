using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>提醒的選項：一個「開始前多久」，或自訂。</summary>
/// <param name="Offset">相對開始的時間；自訂時為 <see langword="null"/>。</param>
/// <param name="Label">顯示的文字。</param>
public sealed record CalendarAlarmChoice(TimeSpan? Offset, string Label)
{
    public bool IsCustom => Offset is null;
}

/// <summary>自訂提醒的單位。</summary>
/// <param name="Length">一個單位的長度。</param>
/// <param name="Label">顯示的文字，例如「分鐘前」。</param>
public sealed record CalendarAlarmUnit(TimeSpan Length, string Label);

/// <summary>一個提醒：選項或自訂的數量與單位。</summary>
public sealed class CalendarAlarmRowViewModel : ObservableObject
{
    private readonly CalendarAlarmEditorViewModel _owner;
    private IReadOnlyList<CalendarAlarmChoice> _choices = [];
    private CalendarAlarmChoice? _selectedChoice;
    private string _amountText = string.Empty;
    private CalendarAlarmUnit _selectedUnit;
    private string _name = string.Empty;

    internal CalendarAlarmRowViewModel(CalendarAlarmEditorViewModel owner, TimeSpan offset)
    {
        _owner = owner;
        _selectedUnit = owner.Units[0];
        RemoveCommand = new RelayCommand(() => _owner.Remove(this), () => _owner.IsEditable);
        SetOffset(offset);
    }

    /// <summary>選項：預設的「開始前多久」、這個提醒原本的值（不是預設選項時）與自訂。</summary>
    public IReadOnlyList<CalendarAlarmChoice> Choices => _choices;

    public CalendarAlarmChoice? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            TimeSpan? previous = Offset;
            if (value is null || !SetProperty(ref _selectedChoice, value))
            {
                return;
            }

            if (value.IsCustom)
            {
                // 自訂從原來的值開始（取能整除的最大單位）；原來的值不能以「開始前多久」表示時從 10 分鐘開始
                TimeSpan before = previous is { } offset && offset <= TimeSpan.Zero ? -offset : TimeSpan.FromMinutes(10);
                _selectedUnit = _owner.Units.LastOrDefault(unit => before.Ticks % unit.Length.Ticks == 0) ?? _owner.Units[0];
                _amountText = (before.Ticks / _selectedUnit.Length.Ticks).ToString(CultureInfo.CurrentCulture);
                OnPropertyChanged(nameof(AmountText));
                OnPropertyChanged(nameof(SelectedUnit));
            }

            Changed();
        }
    }

    /// <summary>選了自訂：顯示數量與單位。</summary>
    public bool IsCustom => _selectedChoice?.IsCustom == true;

    /// <summary>自訂的數量（整數）。</summary>
    public string AmountText
    {
        get => _amountText;
        set
        {
            if (SetProperty(ref _amountText, value ?? string.Empty))
            {
                Changed();
            }
        }
    }

    public IReadOnlyList<CalendarAlarmUnit> Units => _owner.Units;

    public CalendarAlarmUnit SelectedUnit
    {
        get => _selectedUnit;
        set
        {
            if (value is not null && SetProperty(ref _selectedUnit, value))
            {
                Changed();
            }
        }
    }

    /// <summary>相對開始的時間；自訂的值不正確時為 <see langword="null"/>。</summary>
    public TimeSpan? Offset
    {
        get
        {
            if (_selectedChoice is { Offset: { } offset })
            {
                return offset;
            }

            if (!int.TryParse(_amountText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int amount) || amount > CalendarAlarmEditorViewModel.Longest.TotalMinutes)
            {
                return null;
            }

            TimeSpan length = _selectedUnit.Length * amount;
            return length <= CalendarAlarmEditorViewModel.Longest ? -length : null;
        }
    }

    /// <summary>自訂的值的問題；沒有時為 <see langword="null"/>。</summary>
    public string? Error => IsCustom && Offset is null ? CalendarEditingStrings.Get("Alarms.CustomError") : null;

    /// <summary>自動化名稱，例如「提醒 1」。</summary>
    public string Name => _name;

    public string AmountLabel => CalendarEditingStrings.Format("Alarms.CustomAmount", _name);

    public string UnitLabel => CalendarEditingStrings.Format("Alarms.CustomUnit", _name);

    public string RemoveLabel => CalendarEditingStrings.Format("Alarms.Remove", _name);

    public bool IsEditable => _owner.IsEditable;

    public IRelayCommand RemoveCommand { get; }

    internal void SetName(int number)
    {
        _name = CalendarEditingStrings.Format("Alarms.Item", number);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(AmountLabel));
        OnPropertyChanged(nameof(UnitLabel));
        OnPropertyChanged(nameof(RemoveLabel));
    }

    /// <summary>以一個時間重建選項（全天與計時的預設選項不同）。</summary>
    internal void SetOffset(TimeSpan offset)
    {
        _choices = _owner.ChoicesFor(offset);
        _selectedChoice = _choices.First(choice => choice.Offset == offset);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>全天與計時切換之後重建選項，保留目前的值。</summary>
    internal void Rebuild()
    {
        if (Offset is { } offset)
        {
            SetOffset(offset);
        }
        else
        {
            _choices = _owner.ChoicesFor(null);
            _selectedChoice = _choices[^1];
            OnPropertyChanged(string.Empty);
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(IsCustom));
        OnPropertyChanged(nameof(Offset));
        OnPropertyChanged(nameof(Error));
        _owner.RowChanged();
    }
}

/// <summary>
/// 事件的提醒：每個提醒是一列，可以新增到能力描述的上限、移除；預設選項依全天或計時（計時：開始時、5、10、15、30 分鐘、1、2 小時、
/// 1 天、1 週前；全天：當天上午 9 點、前一天上午 9 點、一週前的上午 9 點），也可以自訂（開始前 0 分鐘到 4 週）。
/// 提醒不能以介面表示時唯讀顯示，送出的提醒就是看到的提醒。
/// </summary>
public sealed class CalendarAlarmEditorViewModel : ObservableObject
{
    private readonly StringTable _text = CalendarEditingStrings.Table;
    /// <summary>自訂的提醒最早是開始前 4 週。</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromDays(28);

    private static readonly TimeSpan[] TimedPresets =
    [
        TimeSpan.Zero,
        TimeSpan.FromMinutes(-5),
        TimeSpan.FromMinutes(-10),
        TimeSpan.FromMinutes(-15),
        TimeSpan.FromMinutes(-30),
        TimeSpan.FromHours(-1),
        TimeSpan.FromHours(-2),
        TimeSpan.FromDays(-1),
        TimeSpan.FromDays(-7),
    ];

    // 全天的事件以當天 0 點為開始：當天上午 9 點、前一天上午 9 點、一週前的上午 9 點
    private static readonly TimeSpan[] AllDayPresets = [TimeSpan.FromHours(9), TimeSpan.FromHours(-15), TimeSpan.FromDays(-7) + TimeSpan.FromHours(9)];

    private readonly IReadOnlyList<CalendarAlarm> _seen;
    private readonly Func<bool> _isAllDay;
    private readonly ObservableCollection<CalendarAlarmRowViewModel> _rows = [];
    private bool _isEditable;

    internal CalendarAlarmEditorViewModel(IReadOnlyList<CalendarAlarm> seen, bool editable, int maxAlarms, Func<bool> isAllDay)
    {
        _seen = seen;
        _isEditable = editable;
        _isAllDay = isAllDay;
        MaxAlarms = maxAlarms;
        Units =
        [
            new(TimeSpan.FromMinutes(1), CalendarEditingStrings.Get("Alarms.Unit.Minutes")),
            new(TimeSpan.FromHours(1), CalendarEditingStrings.Get("Alarms.Unit.Hours")),
            new(TimeSpan.FromDays(1), CalendarEditingStrings.Get("Alarms.Unit.Days")),
            new(TimeSpan.FromDays(7), CalendarEditingStrings.Get("Alarms.Unit.Weeks")),
        ];
        Rows = new ReadOnlyObservableCollection<CalendarAlarmRowViewModel>(_rows);
        AddCommand = new RelayCommand(Add, () => IsEditable && _rows.Count < MaxAlarms);
        foreach (CalendarAlarm alarm in seen.OrderBy(alarm => alarm.Offset))
        {
            _rows.Add(new CalendarAlarmRowViewModel(this, alarm.Offset));
        }

        Renumber();
    }

    /// <summary>提醒有任何改變。</summary>
    public event EventHandler? Changed;

    public ReadOnlyObservableCollection<CalendarAlarmRowViewModel> Rows { get; }

    /// <summary>提醒的數量上限。</summary>
    public int MaxAlarms { get; }

    /// <summary>自訂提醒的單位：分鐘、小時、天、週。</summary>
    internal IReadOnlyList<CalendarAlarmUnit> Units { get; }

    /// <summary>可以修改：提醒都能以介面表示，而且角色允許。</summary>
    public bool IsEditable
    {
        get => _isEditable;
        internal set
        {
            if (SetProperty(ref _isEditable, value))
            {
                OnPropertyChanged(nameof(IsReadOnly));
                AddCommand.NotifyCanExecuteChanged();
                foreach (CalendarAlarmRowViewModel row in _rows)
                {
                    row.RemoveCommand.NotifyCanExecuteChanged();
                }
            }
        }
    }

    /// <summary>唯讀：只顯示提醒的摘要。</summary>
    public bool IsReadOnly => !IsEditable;

    /// <summary>提醒不能以介面表示：唯讀顯示並說明。</summary>
    public bool IsUnrepresentable { get; init; }

    /// <summary>唯讀時的說明；可以修改時為 <see langword="null"/>。</summary>
    public string? ReadOnlyNotice => IsUnrepresentable ? CalendarEditingStrings.Get("Alarms.ReadOnly") : null;

    /// <summary>唯讀時列出的提醒；沒有提醒時說明沒有。</summary>
    public string Summary => _seen.Count == 0
        ? CalendarEditingStrings.Get("Alarms.None")
        : string.Join(CalendarStrings.Get("Recurrence.ListSeparator"), _seen.OrderBy(alarm => alarm.Offset).Select(alarm => Describe(alarm.Offset, _isAllDay())));

    /// <summary>沒有提醒。</summary>
    public bool IsEmpty => _rows.Count == 0;

    /// <summary>上限的說明（已達上限時顯示）；未達上限時為 <see langword="null"/>。</summary>
    public string? LimitText => IsEditable && _rows.Count >= MaxAlarms ? CalendarEditingStrings.Format("Alarms.Limit", MaxAlarms) : null;

    /// <summary>問題：自訂的值不正確或超過上限；沒有時為 <see langword="null"/>。</summary>
    public string? Error => !IsEditable ? null
        : _rows.Count > MaxAlarms ? CalendarEditingStrings.Format("Alarms.Limit", MaxAlarms)
        : _rows.Select(row => row.Error).FirstOrDefault(error => error is not null);

    public string Label => _text["Field.Alarms"];

    public string AddText => _text["Alarms.Add"];

    public IRelayCommand AddCommand { get; }

    /// <summary>
    /// 改成的提醒，依時間先後：與看到的提醒是同一個集合時就是看到的提醒（不改變）；有不正確的自訂值時略過那一列（驗證會阻擋儲存）。
    /// </summary>
    public IReadOnlyList<CalendarAlarm> Result
    {
        get
        {
            if (!IsEditable)
            {
                return _seen;
            }

            List<CalendarAlarm> alarms = [.. _rows.Select(row => row.Offset).OfType<TimeSpan>().Distinct().Order().Select(offset => new CalendarAlarm(offset))];
            return alarms.Select(alarm => alarm.Offset).ToHashSet().SetEquals(_seen.Select(alarm => alarm.Offset)) ? _seen : alarms;
        }
    }

    /// <summary>
    /// 一個提醒的文字。計時：「開始時」或「開始前 N 分鐘／小時／天／週」（取能整除的最大單位）；全天：當天、前一天或 N 天前的某個時刻。
    /// </summary>
    public static string Describe(TimeSpan offset, bool allDay)
    {
        if (allDay)
        {
            int days = (int)Math.Floor(offset.TotalDays);
            string time = DateTime.MinValue.Add(offset - TimeSpan.FromDays(days)).ToString("t", CultureInfo.CurrentCulture);
            return days switch
            {
                0 => CalendarEditingStrings.Format("Alarm.SameDay", time),
                -1 => CalendarEditingStrings.Format("Alarm.DayBefore", time),
                < -1 => CalendarEditingStrings.Format("Alarm.DaysBefore", -days, time),
                _ => CalendarEditingStrings.Format("Alarm.DaysAfter", days, time),
            };
        }

        TimeSpan before = -offset;
        return before == TimeSpan.Zero ? CalendarEditingStrings.Get("Alarm.AtStart")
            : before.Ticks % TimeSpan.FromDays(7).Ticks == 0 ? CalendarEditingStrings.Format("Alarm.Weeks", (long)before.TotalDays / 7)
            : before.Ticks % TimeSpan.FromDays(1).Ticks == 0 ? CalendarEditingStrings.Format("Alarm.Days", (long)before.TotalDays)
            : before.Ticks % TimeSpan.FromHours(1).Ticks == 0 ? CalendarEditingStrings.Format("Alarm.Hours", (long)before.TotalHours)
            : CalendarEditingStrings.Format("Alarm.Minutes", (long)Math.Round(before.TotalMinutes));
    }

    /// <summary>新增一個提醒（未達上限時）：計時是開始前 10 分鐘，全天是當天上午 9 點。</summary>
    public void Add()
    {
        if (!IsEditable || _rows.Count >= MaxAlarms)
        {
            return;
        }

        _rows.Add(new CalendarAlarmRowViewModel(this, _isAllDay() ? AllDayPresets[0] : TimeSpan.FromMinutes(-10)));
        Renumber();
        RowChanged();
    }

    /// <summary>以程式設定提醒（新事件的預設值）。</summary>
    internal void Set(IEnumerable<TimeSpan> offsets)
    {
        _rows.Clear();
        foreach (TimeSpan offset in offsets)
        {
            _rows.Add(new CalendarAlarmRowViewModel(this, offset));
        }

        Renumber();
        RowChanged();
    }

    /// <summary>全天與計時切換：計時的事件不能有開始之後的提醒，移除它們；其他的提醒保留並重建選項。</summary>
    internal void AllDayChanged()
    {
        if (!IsEditable)
        {
            OnPropertyChanged(nameof(Summary));
            return;
        }

        if (!_isAllDay())
        {
            foreach (CalendarAlarmRowViewModel row in _rows.Where(row => row.Offset > TimeSpan.Zero).ToList())
            {
                _rows.Remove(row);
            }
        }

        foreach (CalendarAlarmRowViewModel row in _rows)
        {
            row.Rebuild();
        }

        Renumber();
        RowChanged();
    }

    internal void Remove(CalendarAlarmRowViewModel row)
    {
        if (IsEditable && _rows.Remove(row))
        {
            Renumber();
            RowChanged();
        }
    }

    internal void RowChanged()
    {
        AddCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(LimitText));
        OnPropertyChanged(nameof(IsEmpty));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>一列的選項：預設選項，加上那一列的值（不是預設選項時），最後是自訂。</summary>
    internal IReadOnlyList<CalendarAlarmChoice> ChoicesFor(TimeSpan? offset)
    {
        bool allDay = _isAllDay();
        List<TimeSpan> offsets = [.. allDay ? AllDayPresets : TimedPresets];
        if (offset is { } own && !offsets.Contains(own))
        {
            offsets.Add(own);
            offsets.Sort((first, second) => second.CompareTo(first));
        }

        return [.. offsets.Select(value => new CalendarAlarmChoice(value, Describe(value, allDay))), new CalendarAlarmChoice(null, CalendarEditingStrings.Get("Alarm.Custom"))];
    }

    private void Renumber()
    {
        for (int index = 0; index < _rows.Count; index++)
        {
            _rows[index].SetName(index + 1);
        }
    }
}
