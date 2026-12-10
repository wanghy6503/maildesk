using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 欄位的比較：文字逐字比較（換行統一為 LF）；時間比較確切的時刻（全天比較日期、浮動比較牆上時間）與時區；
/// 來賓比較位址與角色的集合（不比較回覆狀態、名稱與順序）；提醒比較「開始前多久」的集合；規則比較正規化的規則。
/// </summary>
internal static class FieldComparison
{
    /// <summary>所有的欄位，依固定的順序。</summary>
    public static IReadOnlyList<CalendarFieldKind> All { get; } =
    [
        CalendarFieldKind.Summary, CalendarFieldKind.Location, CalendarFieldKind.Description, CalendarFieldKind.Time,
        CalendarFieldKind.Transparency, CalendarFieldKind.Guests, CalendarFieldKind.Alarms, CalendarFieldKind.Recurrence,
    ];

    /// <summary>來賓看得到的欄位：修改它們時主辦人的版本遞增序號並通知來賓。</summary>
    public static bool IsVisible(CalendarFieldKind kind) => kind is not (CalendarFieldKind.Alarms or CalendarFieldKind.Transparency);

    /// <summary>兩份欄位中值不同的欄位。</summary>
    public static List<CalendarFieldKind> Differences(CalendarEventFields a, CalendarEventFields b) => [.. All.Where(kind => !Same(kind, a, b))];

    public static bool Same(CalendarFieldKind kind, CalendarEventFields a, CalendarEventFields b) => kind switch
    {
        CalendarFieldKind.Summary => SameText(a.Summary, b.Summary),
        CalendarFieldKind.Location => SameText(a.Location, b.Location),
        CalendarFieldKind.Description => SameText(a.Description, b.Description),
        CalendarFieldKind.Time => SameTime(a, b),
        CalendarFieldKind.Transparency => a.Transparency == b.Transparency,
        CalendarFieldKind.Guests => GuestKeys(a.Guests).SetEquals(GuestKeys(b.Guests)),
        CalendarFieldKind.Alarms => new HashSet<TimeSpan>(a.Alarms.Select(alarm => alarm.Offset)).SetEquals(b.Alarms.Select(alarm => alarm.Offset)),
        _ => RecurrenceRules.Same(a.Recurrence, b.Recurrence),
    };

    /// <summary>同一個時間：種類相同；時刻以秒比較、日期與浮動的牆上時間直接比較。</summary>
    public static bool SameMoment(CalendarTime a, CalendarTime b) => (a.Kind, b.Kind) switch
    {
        (CalendarTimeKind.Instant, CalendarTimeKind.Instant) => a.Instant!.Value.ToUnixTimeSeconds() == b.Instant!.Value.ToUnixTimeSeconds(),
        (CalendarTimeKind.Date, CalendarTimeKind.Date) => a.Date == b.Date,
        (CalendarTimeKind.Floating, CalendarTimeKind.Floating) => Seconds(a.Floating!.Value) == Seconds(b.Floating!.Value),
        _ => false,
    };

    /// <summary>
    /// 同一次發生的識別：都是時刻時比較時刻；有一邊是日期時比較日期（計時的系列中只寫日期的識別指那一天）；其他比較牆上時間。
    /// </summary>
    public static bool SameOccurrence(CalendarTime a, CalendarTime b)
    {
        if (a.Instant is { } one && b.Instant is { } two)
        {
            return one.ToUnixTimeSeconds() == two.ToUnixTimeSeconds();
        }

        if (a.Date is not null || b.Date is not null)
        {
            return DayOf(a) == DayOf(b);
        }

        return Seconds(WallOf(a)) == Seconds(WallOf(b));
    }

    /// <summary>時區的比較用的名稱：資料庫的時區是正式的名稱，其他照原樣；全天與沒有時區的浮動為 <see langword="null"/>。</summary>
    public static string? ZoneKey(CalendarEventFields fields) =>
        fields.IsAllDay || fields.TimeZone is not { } zone ? null : TimeForm.CanonicalZone(zone) ?? zone;

    private static bool SameTime(CalendarEventFields a, CalendarEventFields b) =>
        SameMoment(a.Start, b.Start) && SameMoment(a.End, b.End) && string.Equals(ZoneKey(a), ZoneKey(b), StringComparison.Ordinal);

    private static bool SameText(string a, string b) => string.Equals(a.ReplaceLineEndings("\n"), b.ReplaceLineEndings("\n"), StringComparison.Ordinal);

    private static HashSet<(string Address, CalendarAttendeeRole Role)> GuestKeys(IReadOnlyList<CalendarAttendee> guests) =>
        [.. guests.Select(guest => (AddressEquivalence.Normalize(guest.Person.Address), guest.Role))];

    private static long Seconds(DateTime wall) => wall.Ticks / TimeSpan.TicksPerSecond;

    private static DateOnly DayOf(CalendarTime time) => time.Date ?? DateOnly.FromDateTime(WallOf(time));

    private static DateTime WallOf(CalendarTime time) => time.Instant?.DateTime ?? time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue);
}
