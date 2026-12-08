using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar;

/// <summary>行事曆的檢視。</summary>
public enum CalendarViewMode
{
    Day,
    Week,
    Month,
    Agenda,
}

/// <summary>檢視顯示的一段日期：包含開始日、不包含結束日。</summary>
/// <param name="Mode">檢視。</param>
/// <param name="Start">第一天。</param>
/// <param name="End">最後一天的隔天。</param>
public readonly record struct CalendarPeriod(CalendarViewMode Mode, DateOnly Start, DateOnly End)
{
    /// <summary>天數。</summary>
    public int DayCount => End.DayNumber - Start.DayNumber;

    /// <summary>日期是否在這段期間中。</summary>
    public bool Contains(DateOnly date) => date >= Start && date < End;

    /// <summary>期間中的每一天。</summary>
    public IEnumerable<DateOnly> Days()
    {
        for (DateOnly day = Start; day < End; day = day.AddDays(1))
        {
            yield return day;
        }
    }
}

/// <summary>檢視的期間、上一段與下一段、月的格線與議程的分頁；都是純函式。</summary>
public static class CalendarPeriods
{
    /// <summary>議程一次列出的天數，也是往後載入時每次增加的天數。</summary>
    public const int AgendaDays = 30;

    /// <summary>
    /// 包含 <paramref name="anchor"/> 的期間：日是那一天；週是那一天所在的一週（從 <paramref name="firstDayOfWeek"/> 開始）；
    /// 月是那個月的第一天到下個月的第一天；議程是那一天起的 30 天。
    /// </summary>
    public static CalendarPeriod For(CalendarViewMode mode, DateOnly anchor, DayOfWeek firstDayOfWeek) => mode switch
    {
        CalendarViewMode.Day => new(mode, anchor, anchor.AddDays(1)),
        CalendarViewMode.Week => WeekOf(anchor, firstDayOfWeek),
        CalendarViewMode.Month => new(mode, new DateOnly(anchor.Year, anchor.Month, 1), new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(1)),
        CalendarViewMode.Agenda => new(mode, anchor, anchor.AddDays(AgendaDays)),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown calendar view."),
    };

    /// <summary>
    /// 上一段（<paramref name="direction"/> 為 -1）或下一段（1）的基準日：日、週與議程以天數移動，月以月份移動
    /// （1 月 31 日的下個月是 2 月的最後一天）。
    /// </summary>
    public static DateOnly Step(CalendarViewMode mode, DateOnly anchor, int direction)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "The direction must be -1 or 1.");
        }

        return mode switch
        {
            CalendarViewMode.Day => anchor.AddDays(direction),
            CalendarViewMode.Week => anchor.AddDays(7 * direction),
            CalendarViewMode.Month => anchor.AddMonths(direction),
            CalendarViewMode.Agenda => anchor.AddDays(AgendaDays * direction),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown calendar view."),
        };
    }

    /// <summary>議程往後載入：結束日再延後 30 天，開始日不變。</summary>
    public static CalendarPeriod Extend(CalendarPeriod agenda)
    {
        if (agenda.Mode != CalendarViewMode.Agenda)
        {
            throw new ArgumentException("Only the agenda can be extended.", nameof(agenda));
        }

        return agenda with { End = agenda.End.AddDays(AgendaDays) };
    }

    /// <summary>
    /// 月的格線：從包含那個月第一天的一週開始，到包含最後一天的一週結束（整週，所以是 4 到 6 週）。
    /// </summary>
    public static (DateOnly Start, DateOnly End) MonthGrid(DateOnly month, DayOfWeek firstDayOfWeek)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        DateOnly last = first.AddMonths(1).AddDays(-1);
        DateOnly start = WeekOf(first, firstDayOfWeek).Start;
        DateOnly end = WeekOf(last, firstDayOfWeek).End;
        return (start, end);
    }

    /// <summary>檢視實際要顯示的日期範圍：月是整週的格線，其他就是期間本身。</summary>
    public static (DateOnly Start, DateOnly End) VisibleRange(CalendarPeriod period, DayOfWeek firstDayOfWeek) =>
        period.Mode == CalendarViewMode.Month ? MonthGrid(period.Start, firstDayOfWeek) : (period.Start, period.End);

    /// <summary>
    /// 日期範圍在本機時區對應的時間視窗：開始日的午夜到結束日的午夜。午夜不存在（日光節約時間在午夜開始）時往後移到存在的時間，
    /// 重複時取較早的一次。
    /// </summary>
    public static CalendarWindow ToWindow(DateOnly start, DateOnly end, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return new CalendarWindow(StartOfDay(start, zone), StartOfDay(end, zone));
    }

    /// <summary>那一天在本機時區開始的時刻。</summary>
    public static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime wall = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(wall))
        {
            wall = wall.AddMinutes(15);
        }

        TimeSpan offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }

    private static CalendarPeriod WeekOf(DateOnly day, DayOfWeek firstDayOfWeek)
    {
        int back = ((int)day.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        DateOnly start = day.AddDays(-back);
        return new CalendarPeriod(CalendarViewMode.Week, start, start.AddDays(7));
    }
}
