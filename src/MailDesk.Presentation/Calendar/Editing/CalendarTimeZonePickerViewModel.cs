using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>時區選擇器的一個時區：在地化的名稱、資料庫的名稱與目前的位移。</summary>
public sealed class CalendarTimeZoneChoice
{
    internal CalendarTimeZoneChoice(CalendarTimeZoneInfo zone)
    {
        Zone = zone;
        OffsetText = CalendarTimeZonePickerViewModel.OffsetText(zone.Offset);
        Detail = CalendarEditingStrings.Format("TimeZone.Detail", zone.Id, OffsetText);
        AutomationName = string.Equals(zone.DisplayName, zone.Id, StringComparison.Ordinal)
            ? Detail
            : CalendarEditingStrings.Format("TimeZone.Name", zone.DisplayName, Detail);
    }

    public CalendarTimeZoneInfo Zone { get; }

    public string Id => Zone.Id;

    public string DisplayName => Zone.DisplayName;

    /// <summary>「UTC+08:00」。</summary>
    public string OffsetText { get; }

    /// <summary>資料庫的名稱與位移，例如「Asia/Taipei · UTC+08:00」。</summary>
    public string Detail { get; }

    /// <summary>名稱、資料庫的名稱與位移。</summary>
    public string AutomationName { get; }
}

/// <summary>
/// 計時的事件的時區：目前的時區，以及可以搜尋的完整清單（在地化的名稱、資料庫的名稱與城市、位移，例如「台北」「Taipei」「+8」）。
/// 原文的時區無法辨識（檔內的自訂時區）或時間是浮動的時候，顯示原來的名稱或「浮動」，直到使用者選擇另一個時區。
/// </summary>
public sealed partial class CalendarTimeZonePickerViewModel : ObservableObject
{
    private readonly StringTable _text = CalendarEditingStrings.Table;
    private readonly ICalendarTimeZones _zones;
    private readonly Func<DateTimeOffset> _at;
    private IReadOnlyList<CalendarTimeZoneChoice> _all = [];
    private IReadOnlyList<CalendarTimeZoneChoice> _results = [];
    private CalendarTimeZoneChoice? _selectedResult;
    private string _searchText = string.Empty;
    private string? _id;
    private string? _original;
    private bool _isOpen;
    private bool _isEnabled = true;

    /// <param name="zones">時區的清單與換算。</param>
    /// <param name="at">位移的時刻（事件的開始）。</param>
    /// <param name="id">資料庫中的時區；浮動或無法辨識時為 <see langword="null"/>。</param>
    /// <param name="original">無法辨識的原時區的名稱；浮動時為 <see langword="null"/>。</param>
    internal CalendarTimeZonePickerViewModel(ICalendarTimeZones zones, Func<DateTimeOffset> at, string? id, string? original)
    {
        _zones = zones;
        _at = at;
        _id = id;
        _original = original;
        ToggleCommand = new RelayCommand(Toggle, () => IsEnabled);
        ChooseCommand = new RelayCommand<CalendarTimeZoneChoice>(choice =>
        {
            if (choice is not null)
            {
                Choose(choice.Id);
            }
        });
    }

    /// <summary>使用者選擇了另一個時區。</summary>
    public event EventHandler? Changed;

    /// <summary>目前的時區（資料庫的名稱）；浮動或無法辨識而使用者還沒有選擇時為 <see langword="null"/>。</summary>
    public string? SelectedId => _id;

    /// <summary>原文的時區無法辨識：保留原來的名稱。</summary>
    public bool IsUnrecognized => _id is null && _original is not null;

    /// <summary>時間是浮動的（沒有時區）。</summary>
    public bool IsFloating => _id is null && _original is null;

    /// <summary>目前時區的顯示：在地化的名稱與位移；無法辨識時是原來的名稱，浮動時說明沒有時區。</summary>
    public string Text => _id is { } id && _zones.Find(id, _at()) is { } zone
        ? new CalendarTimeZoneChoice(zone).AutomationName
        : _original is { } original ? CalendarEditingStrings.Format("TimeZone.Unrecognized", original)
        : CalendarEditingStrings.Get("TimeZone.Floating");

    /// <summary>選擇器可以使用（來賓不能改時間）。</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        internal set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                ToggleCommand.NotifyCanExecuteChanged();
                if (!value)
                {
                    IsOpen = false;
                }
            }
        }
    }

    /// <summary>搜尋與清單顯示中。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!SetProperty(ref _isOpen, value && IsEnabled))
            {
                return;
            }

            if (_isOpen)
            {
                _all = [.. _zones.GetZones(_at()).Select(zone => new CalendarTimeZoneChoice(zone))];
                _searchText = string.Empty;
                OnPropertyChanged(nameof(SearchText));
                Filter();
            }
        }
    }

    /// <summary>搜尋的文字：名稱、城市或位移（例如「+8」「UTC+05:30」）。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                Filter();
            }
        }
    }

    /// <summary>符合搜尋的時區，依位移與名稱排序。</summary>
    public IReadOnlyList<CalendarTimeZoneChoice> Results => _results;

    /// <summary>清單中選取的時區（以方向鍵移動）；按 Enter 或點選時才成為事件的時區。</summary>
    public CalendarTimeZoneChoice? SelectedResult
    {
        get => _selectedResult;
        set => SetProperty(ref _selectedResult, value);
    }

    /// <summary>沒有符合的時區。</summary>
    public bool HasNoResults => _isOpen && _results.Count == 0;

    public string Label => _text["Field.TimeZone"];

    public string ChangeLabel => _text["TimeZone.Change"];

    public string SearchLabel => _text["TimeZone.Search"];

    public string ResultsLabel => _text["TimeZone.Results"];

    public string NoResultsText => _text["TimeZone.NoMatch"];

    /// <summary>開啟或關閉搜尋。</summary>
    public IRelayCommand ToggleCommand { get; }

    /// <summary>選擇一個時區；參數是清單中的時區。</summary>
    public IRelayCommand<CalendarTimeZoneChoice> ChooseCommand { get; }

    /// <summary>「UTC+08:00」的形式。</summary>
    public static string OffsetText(TimeSpan offset) =>
        "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// 時區是否符合搜尋：位移的寫法（「+8」「-03:30」「UTC+5」「GMT-4」）比對時區在那個時刻的位移；其他文字不分大小寫比對資料庫的名稱
    /// （底線當作空白，所以城市名稱可以有空白）與在地化的名稱。空的搜尋符合所有的時區。
    /// </summary>
    public static bool Matches(CalendarTimeZoneInfo zone, string query)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(query);
        string text = query.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        if (ParseOffset(text) is { } offset)
        {
            return zone.Offset == offset;
        }

        return zone.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
            || zone.Id.Replace('_', ' ').Contains(text, StringComparison.OrdinalIgnoreCase)
            || zone.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>選擇資料庫中的一個時區並關閉搜尋。</summary>
    public void Choose(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        IsOpen = false;
        if (string.Equals(id, _id, StringComparison.Ordinal))
        {
            return;
        }

        _id = id;
        _original = null;
        OnPropertyChanged(string.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>以程式設定時區（切換為計時的事件時是本機時區），不引發 <see cref="Changed"/>。</summary>
    internal void Reset(string? id, string? original)
    {
        _id = id;
        _original = original;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>位移改變（開始的時間改變）之後重新顯示。</summary>
    internal void Refresh() => OnPropertyChanged(nameof(Text));

    private static TimeSpan? ParseOffset(string text)
    {
        Match match = OffsetPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        int hours = int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture);
        int minutes = match.Groups["minutes"].Success ? int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture) : 0;
        if (hours > 14 || minutes > 59)
        {
            return null;
        }

        TimeSpan offset = new(hours, minutes, 0);
        return match.Groups["sign"].Value == "+" ? offset : -offset;
    }

    [GeneratedRegex(@"^(?:UTC|GMT)?\s*(?<sign>[+\-−])\s*(?<hours>\d{1,2})(?::?(?<minutes>\d{2}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OffsetPattern();

    private void Toggle() => IsOpen = !IsOpen;

    private void Filter()
    {
        // 許多時區共用同一個 Windows 的顯示名稱（例如「大阪、札幌、東京」也是其他城市的名稱），名稱本身符合的排在前面
        string text = _searchText.Trim();
        _results = [.. _all
            .Where(choice => Matches(choice.Zone, text))
            .OrderBy(choice => text.Length > 0 && !choice.Id.Replace('_', ' ').Contains(text, StringComparison.OrdinalIgnoreCase))];
        SelectedResult = _results.FirstOrDefault(choice => choice.Id == _id) ?? (_results.Count > 0 ? _results[0] : null);
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(HasNoResults));
    }
}
