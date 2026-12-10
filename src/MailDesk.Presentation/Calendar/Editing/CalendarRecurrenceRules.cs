using System.Globalization;
using System.Text;
using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>介面可以表示的重複規則的運算：補上由開始日期決定的部分、比較兩個規則是否相同、寫成規則的文字（供摘要使用）。</summary>
internal static class CalendarRecurrenceRules
{
    private static readonly (CalendarWeekdays Flag, DayOfWeek Day, string Code)[] Days =
    [
        (CalendarWeekdays.Sunday, DayOfWeek.Sunday, "SU"),
        (CalendarWeekdays.Monday, DayOfWeek.Monday, "MO"),
        (CalendarWeekdays.Tuesday, DayOfWeek.Tuesday, "TU"),
        (CalendarWeekdays.Wednesday, DayOfWeek.Wednesday, "WE"),
        (CalendarWeekdays.Thursday, DayOfWeek.Thursday, "TH"),
        (CalendarWeekdays.Friday, DayOfWeek.Friday, "FR"),
        (CalendarWeekdays.Saturday, DayOfWeek.Saturday, "SA"),
    ];

    /// <summary>星期對應的旗標。</summary>
    public static CalendarWeekdays Flag(DayOfWeek day) => Days.First(entry => entry.Day == day).Flag;

    /// <summary>
    /// 補上沒有寫明、由開始日期決定的部分：每週沒有星期時是開始日期的星期；每月與每年沒有某日或第幾個星期幾時是開始日期的那一天；
    /// 每年沒有月份時是開始日期的月份。補上之後意思相同的兩個規則相等。
    /// </summary>
    public static CalendarRecurrenceRule Normalize(CalendarRecurrenceRule rule, DateOnly start)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Frequency switch
        {
            CalendarFrequency.Weekly => rule with
            {
                Weekdays = rule.Weekdays == CalendarWeekdays.None ? Flag(start.DayOfWeek) : rule.Weekdays,
                MonthDay = null,
                NthWeekday = null,
                Month = null,
            },
            CalendarFrequency.Monthly => rule with
            {
                Weekdays = CalendarWeekdays.None,
                MonthDay = rule.MonthDay is null && rule.NthWeekday is null ? start.Day : rule.MonthDay,
                Month = null,
            },
            CalendarFrequency.Yearly => rule with
            {
                Weekdays = CalendarWeekdays.None,
                MonthDay = rule.MonthDay is null && rule.NthWeekday is null ? start.Day : rule.MonthDay,
                Month = rule.Month ?? start.Month,
            },
            _ => rule with { Weekdays = CalendarWeekdays.None, MonthDay = null, NthWeekday = null, Month = null },
        };
    }

    /// <summary>日期在當月是第幾個星期幾（1 到 4；第五個寫成最後一個，-1）。</summary>
    public static CalendarNthWeekday NthOf(DateOnly date)
    {
        int ordinal = ((date.Day - 1) / 7) + 1;
        return new CalendarNthWeekday(ordinal == 5 ? -1 : ordinal, date.DayOfWeek);
    }

    /// <summary>
    /// 開始日期由 <paramref name="previous"/> 改成 <paramref name="start"/> 時，規則中由舊的開始日期決定的部分跟著改：
    /// 每週只有舊的開始那一天的星期、每月或每年的某日是舊的開始那一日、第幾個星期幾是舊的開始的那一個、每年的月份是舊的開始的月份。
    /// 其他的值是使用者明確選的，保留；系列的第一次因此仍在開始的那一天。
    /// </summary>
    public static CalendarRecurrenceRule Follow(CalendarRecurrenceRule rule, DateOnly previous, DateOnly start)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule with
        {
            Weekdays = rule.Frequency == CalendarFrequency.Weekly && rule.Weekdays == Flag(previous.DayOfWeek) ? Flag(start.DayOfWeek) : rule.Weekdays,
            MonthDay = rule.MonthDay == previous.Day ? start.Day : rule.MonthDay,
            NthWeekday = rule.NthWeekday == NthOf(previous) ? NthOf(start) : rule.NthWeekday,
            Month = rule.Month == previous.Month ? start.Month : rule.Month,
        };
    }

    /// <summary>兩個規則（或不重複）的意思相同。</summary>
    public static bool Equivalent(CalendarRecurrenceRule? first, CalendarRecurrenceRule? second, DateOnly start) =>
        (first, second) switch
        {
            (null, null) => true,
            ({ } a, { } b) => Normalize(a, start) == Normalize(b, start),
            _ => false,
        };

    /// <summary>規則的 <c>RRULE</c> 值（只用來產生摘要；寫入伺服器的規則由編輯服務產生）。截止只寫日期。</summary>
    public static string ToRuleText(CalendarRecurrenceRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        CultureInfo invariant = CultureInfo.InvariantCulture;
        var text = new StringBuilder("FREQ=").Append(rule.Frequency.ToString().ToUpperInvariant());
        if (rule.Interval != 1)
        {
            text.Append(invariant, $";INTERVAL={rule.Interval}");
        }

        if (rule.Weekdays != CalendarWeekdays.None)
        {
            text.Append(";BYDAY=").AppendJoin(',', Days.Where(entry => rule.Weekdays.HasFlag(entry.Flag)).Select(entry => entry.Code));
        }

        if (rule.Month is { } month)
        {
            text.Append(invariant, $";BYMONTH={month}");
        }

        if (rule.MonthDay is { } day)
        {
            text.Append(invariant, $";BYMONTHDAY={day}");
        }

        if (rule.NthWeekday is { } nth)
        {
            text.Append(invariant, $";BYDAY={nth.Ordinal}{Days.First(entry => entry.Day == nth.Day).Code}");
        }

        if (rule.Count is { } count)
        {
            text.Append(invariant, $";COUNT={count}");
        }
        else if (rule.Until is { } until && DateOf(until) is { } date)
        {
            text.Append(";UNTIL=").Append(date.ToString("yyyyMMdd", invariant));
        }

        return text.ToString();
    }

    /// <summary>時間的日期部分：全天是日期，浮動是牆上時間的日期，確切的時刻是它的位移下的日期。</summary>
    public static DateOnly? DateOf(CalendarTime time) =>
        time.Date ?? (time.Floating is { } wall ? DateOnly.FromDateTime(wall) : time.Instant is { } instant ? DateOnly.FromDateTime(instant.DateTime) : null);
}
