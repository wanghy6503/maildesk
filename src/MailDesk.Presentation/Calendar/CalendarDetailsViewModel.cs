using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;

namespace MailDesk.Presentation.Calendar;

/// <summary>詳情中的一位與會者：名稱（沒有時是位址）與回覆狀態。</summary>
/// <param name="Text">顯示的文字。</param>
public sealed record CalendarAttendeeRow(string Text);

/// <summary>
/// 選取的事件的詳情（唯讀）：標題、本機時間（原時區不同時另外顯示）、重複的摘要、地點、行事曆與帳號、主辦人、與會者（前 20 位與總數）、
/// 我的回覆狀態與描述，以及「重複太頻繁」等標示的說明。地點與描述是不可信的純文字，其中的網址經過連結的確認才開啟。
/// 發生本身就有的欄位立即顯示，描述與與會者等在讀到原文之後補上。
/// </summary>
public sealed partial class CalendarDetailsViewModel : ObservableObject
{
    /// <summary>列出的與會者上限，其餘只說明總數。</summary>
    public const int MaxAttendees = 20;

    private readonly Func<string, Task>? _openLink;
    private readonly TimeZoneInfo _zone;
    private CalendarEventDetails? _details;
    private CalendarEventRole? _role;
    private bool _canEdit;
    private bool _canDelete;
    private bool _canPropose;

    internal CalendarDetailsViewModel(CalendarEventItemViewModel item, TimeZoneInfo zone, Func<string, Task>? openLink)
    {
        Item = item;
        _zone = zone;
        _openLink = openLink;
        OpenLinkCommand = new AsyncRelayCommand<string>(OpenAsync, address => _openLink is not null && address is not null);
        CultureInfo culture = CultureInfo.CurrentCulture;
        TimeText = DescribeTime(item.Occurrence, zone, culture);
        LocationSegments = CalendarTextLinks.Split(item.Occurrence.Location);
        CalendarText = CalendarStrings.Format("Details.Calendar", item.CalendarName, item.AccountName);
        MyAnswerText = item.Occurrence.MyParticipation is { } answer ? CalendarStrings.Format("Details.MyAnswer", Participation(answer)) : null;
        List<string> notices = [];
        if (item.IsCancelled)
        {
            notices.Add(CalendarStrings.Get("Notice.Cancelled"));
        }

        if (item.HasUnsyncedChange)
        {
            notices.Add(CalendarStrings.Get("Notice.Unsynced"));
        }

        switch (item.Occurrence.Expansion)
        {
            case CalendarExpansion.Partial:
                notices.Add(CalendarStrings.Get("Notice.Partial"));
                break;
            case CalendarExpansion.FirstOnly:
                notices.Add(CalendarStrings.Get("Notice.FirstOnly"));
                break;
        }

        Notices = notices;
        Apply(null);
    }

    public CalendarEventItemViewModel Item { get; }

    public string Title => Item.Title;

    /// <summary>本機時區的時間。</summary>
    public string TimeText { get; }

    /// <summary>原時區的時間：只在原時區在那個時刻的位移與本機不同時有值。</summary>
    public string? OriginalTimeText { get; private set; }

    /// <summary>重複的摘要；不重複時為 <see langword="null"/>。</summary>
    public string? RecurrenceText { get; private set; }

    /// <summary>地點（文字與連結）；沒有地點時是空的。</summary>
    public IReadOnlyList<CalendarTextSegment> LocationSegments { get; }

    public bool HasLocation => LocationSegments.Count > 0;

    /// <summary>「行事曆名稱（帳號）」。</summary>
    public string CalendarText { get; }

    /// <summary>主辦人；沒有時為 <see langword="null"/>。</summary>
    public string? OrganizerText { get; private set; }

    /// <summary>前 20 位與會者。</summary>
    public IReadOnlyList<CalendarAttendeeRow> Attendees { get; private set; } = [];

    /// <summary>與會者的總數（超過列出的數量時說明還有幾位）；沒有與會者時為 <see langword="null"/>。</summary>
    public string? AttendeesSummary { get; private set; }

    /// <summary>我的回覆狀態；我不是與會者時為 <see langword="null"/>。</summary>
    public string? MyAnswerText { get; }

    /// <summary>描述（文字與連結）；沒有描述時是空的。</summary>
    public IReadOnlyList<CalendarTextSegment> DescriptionSegments { get; private set; } = [];

    public bool HasDescription => DescriptionSegments.Count > 0;

    /// <summary>標示的說明：已取消、尚未同步、重複太頻繁。</summary>
    public IReadOnlyList<string> Notices { get; }

    /// <summary>開啟地點或描述中的連結（經過連結的確認）；參數是連結的網址。</summary>
    public IAsyncRelayCommand<string> OpenLinkCommand { get; }

    /// <summary>讀到原文之後補上描述、主辦人、與會者、原時區的名稱與重複的摘要。</summary>
    internal void Apply(CalendarEventDetails? details)
    {
        _details = details;
        CalendarOccurrence occurrence = Item.Occurrence;
        OriginalTimeText = DescribeOriginal(occurrence, _zone, details?.TimeZone, CultureInfo.CurrentCulture);
        RecurrenceText = !occurrence.IsRecurring ? null
            : details is null ? CalendarStrings.Get("Recurrence.Repeats")
            : CalendarRecurrenceText.Describe(details.RecurrenceRule, details.SeriesStart ?? Item.FirstDay, CultureInfo.CurrentCulture);
        OrganizerText = details?.Organizer is { } organizer ? CalendarStrings.Format("Details.Organizer", PersonText(organizer)) : null;
        IReadOnlyList<CalendarAttendee> attendees = details?.Attendees ?? [];
        Attendees = [.. attendees.Take(MaxAttendees).Select(attendee => new CalendarAttendeeRow(
            CalendarStrings.Format("Details.Attendee", PersonText(attendee.Person), Participation(attendee.Participation))))];
        AttendeesSummary = attendees.Count == 0 ? null
            : attendees.Count > MaxAttendees ? CalendarStrings.Format("Details.AttendeesMore", attendees.Count, attendees.Count - MaxAttendees)
            : CalendarStrings.Format("Details.AttendeesCount", attendees.Count);
        DescriptionSegments = details is { Description.Length: > 0 } ? CalendarTextLinks.Split(details.Description) : [];
        OnPropertyChanged(string.Empty);
    }

    /// <summary>詳情已讀到原文。</summary>
    public bool IsComplete => _details is not null;

    /// <summary>我在事件中的角色；還沒讀到時為 <see langword="null"/>（不顯示動作）。</summary>
    public CalendarEventRole? Role => _role;

    /// <summary>
    /// 「編輯」（主辦人）或「編輯提醒」（來賓）；唯讀的事件、角色還沒讀到或不能編輯事件時不顯示。
    /// </summary>
    public bool CanEdit => _canEdit && _role is CalendarEventRole.Organizer or CalendarEventRole.Guest;

    /// <summary>「刪除」（主辦人）或「從我的行事曆移除」（來賓）；唯讀的事件、角色還沒讀到或不能刪除事件時不顯示。</summary>
    public bool CanDelete => _canDelete && _role is CalendarEventRole.Organizer or CalendarEventRole.Guest;

    /// <summary>「提議新時間」：只有來賓，而且可以提議時。</summary>
    public bool CanProposeNewTime => _canPropose && _role == CalendarEventRole.Guest;

    /// <summary>有任何動作的按鈕。</summary>
    public bool HasActions => CanEdit || CanDelete || CanProposeNewTime;

    public string ProposeLabel { get; } = CalendarStrings.Get("Details.ProposeTime");

    public string EditLabel => CalendarStrings.Get(_role == CalendarEventRole.Guest ? "Details.EditAlarms" : "Details.Edit");

    public string DeleteLabel => CalendarStrings.Get(_role == CalendarEventRole.Guest ? "Details.Remove" : "Details.Delete");

    /// <summary>
    /// 讀到角色之後顯示依角色的動作（主辦人：編輯、刪除；來賓：編輯提醒、提議新時間、從我的行事曆移除；唯讀：沒有）。
    /// </summary>
    internal void ApplyRole(CalendarEventRole role, bool canEdit, bool canDelete, bool canPropose = false)
    {
        _role = role;
        _canEdit = canEdit;
        _canDelete = canDelete;
        _canPropose = canPropose;
        OnPropertyChanged(nameof(Role));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanProposeNewTime));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(EditLabel));
        OnPropertyChanged(nameof(DeleteLabel));
    }

    /// <summary>本機時間：全天的是日期（多天時是範圍），計時的是日期加上開始與結束的時刻（跨日時兩邊都有日期）。</summary>
    internal static string DescribeTime(CalendarOccurrence occurrence, TimeZoneInfo zone, CultureInfo culture)
    {
        if (occurrence.IsAllDay && occurrence.Start.Date is { } first)
        {
            DateOnly last = (occurrence.End.Date ?? first.AddDays(1)).AddDays(-1);
            return last <= first
                ? CalendarStrings.Format("Details.AllDay", first.ToString("D", culture))
                : CalendarStrings.Format("Details.AllDayRange", first.ToString("D", culture), last.ToString("D", culture));
        }

        DateTime start = TimeZoneInfo.ConvertTime(occurrence.StartsAt, zone).DateTime;
        DateTime end = TimeZoneInfo.ConvertTime(occurrence.EndsAt, zone).DateTime;
        return Range(start, end, culture);
    }

    /// <summary>
    /// 原時區的時間：開始是確切的時刻，而它的位移（原時區在那個時刻的位移）與本機在那個時刻的位移不同時，以原時區的牆上時間顯示，
    /// 並加上原時區的名稱（沒有名稱時以位移代替）。位移相同時兩邊的時間一樣，不重複顯示。
    /// </summary>
    internal static string? DescribeOriginal(CalendarOccurrence occurrence, TimeZoneInfo zone, string? zoneName, CultureInfo culture)
    {
        if (occurrence.Start.Instant is not { } start || zone.GetUtcOffset(start) == start.Offset)
        {
            return null;
        }

        DateTimeOffset end = occurrence.End.Instant ?? start;
        DateTime originalEnd = end.ToOffset(start.Offset).DateTime;
        string label = zoneName ?? OffsetText(start.Offset);
        return CalendarStrings.Format("Details.OriginalTime", label, Range(start.DateTime, originalEnd, culture));
    }

    private static string Range(DateTime start, DateTime end, CultureInfo culture)
    {
        string startText = start.ToString("D", culture) + " " + start.ToString("t", culture);
        if (end <= start)
        {
            return startText;
        }

        string endText = end.Date == start.Date ? end.ToString("t", culture) : end.ToString("D", culture) + " " + end.ToString("t", culture);
        return CalendarStrings.Format("Details.TimeRange", startText, endText);
    }

    private static string OffsetText(TimeSpan offset) =>
        "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    private static string PersonText(InvitePerson person) =>
        string.IsNullOrWhiteSpace(person.Name) ? person.Address
        : string.IsNullOrEmpty(person.Address) ? person.Name
        : CalendarStrings.Format("Details.Person", person.Name, person.Address);

    internal static string Participation(InviteParticipation participation) => CalendarStrings.Get("Answer." + participation);

    private Task OpenAsync(string? address) => _openLink is not null && address is not null ? _openLink(address) : Task.CompletedTask;
}
