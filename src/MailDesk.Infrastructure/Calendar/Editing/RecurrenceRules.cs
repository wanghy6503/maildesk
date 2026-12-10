using System.Globalization;
using MailDesk.Core.Calendar;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 一個 <c>RRULE</c> 的值：以分號分隔的各部分，依原文的順序與寫法；修改一部分時其他部分照原樣。
/// </summary>
internal sealed class RuleValue
{
    private readonly List<KeyValuePair<string, string>> _parts;

    private RuleValue(List<KeyValuePair<string, string>> parts) => _parts = parts;

    public IReadOnlyList<KeyValuePair<string, string>> Parts => _parts;

    public static RuleValue Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        List<KeyValuePair<string, string>> parts = [];
        foreach (string part in value.Split(';'))
        {
            if (part.Length == 0)
            {
                continue;
            }

            int equals = part.IndexOf('=', StringComparison.Ordinal);
            parts.Add(equals < 0 ? KeyValuePair.Create(part, string.Empty) : KeyValuePair.Create(part[..equals], part[(equals + 1)..]));
        }

        return new RuleValue(parts);
    }

    /// <summary>名稱是 <paramref name="name"/>（不分大小寫，去掉空白）的部分的值；沒有時為 <see langword="null"/>。</summary>
    public string? Get(string name) => _parts.FirstOrDefault(part => Is(part.Key, name)) is { Key: not null } found ? found.Value.Trim() : null;

    public bool Has(string name) => _parts.Any(part => Is(part.Key, name));

    /// <summary>換掉一部分的值（保留名稱原來的寫法與位置），沒有時加在最後；<paramref name="value"/> 為 <see langword="null"/> 時去掉那一部分。</summary>
    public RuleValue With(string name, string? value)
    {
        List<KeyValuePair<string, string>> parts = [];
        bool set = false;
        foreach (KeyValuePair<string, string> part in _parts)
        {
            if (!Is(part.Key, name))
            {
                parts.Add(part);
                continue;
            }

            if (value is not null && !set)
            {
                parts.Add(KeyValuePair.Create(part.Key, value));
                set = true;
            }
        }

        if (value is not null && !set)
        {
            parts.Add(KeyValuePair.Create(name, value));
        }

        return new RuleValue(parts);
    }

    public override string ToString() => string.Join(';', _parts.Select(part => part.Value.Length == 0 && !part.Key.Contains('=', StringComparison.Ordinal) ? part.Key : part.Key + "=" + part.Value));

    private static bool Is(string key, string name) => string.Equals(key.Trim(), name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 重複規則的讀寫：介面可以表示的規則與 <see cref="CalendarRecurrenceRule"/> 互轉，以及移動系列時對規則的調整。
/// </summary>
/// <remarks>
/// 可以表示的規則：頻率是每天、每週、每月或每年；間隔 1 到 999；每週可以有不帶序數的星期；每月可以有單一的某日（1 到 31 或 -1）
/// 或單一的第幾個星期幾（1 到 5 或 -1）；每年可以有單一的月份加上單一的某日或第幾個星期幾，或都沒有；結束是沒有、次數（1 到 999）或截止；
/// 可以有一週的第一天（寫回時保留原值）。其他部分、重複的部分或超出範圍的值都不能表示。
/// 寫出的規則讀回時得到同一個規則，所以同一筆編輯重新套用時可以判斷已經寫入。
/// </remarks>
internal static class RecurrenceRules
{
    public const int MaxInterval = 999;

    public const int MaxCount = 999;

    private static readonly string[] Allowed = ["FREQ", "INTERVAL", "BYDAY", "BYMONTHDAY", "BYMONTH", "COUNT", "UNTIL", "WKST"];

    /// <summary>移動日期時不能跟著調整的部分：有它們的規則不能整體移到其他日期。</summary>
    private static readonly string[] DateBound = ["BYMONTHDAY", "BYMONTH", "BYYEARDAY", "BYWEEKNO", "BYSETPOS"];

    /// <summary>移動時刻時不能跟著調整的部分。</summary>
    private static readonly string[] TimeBound = ["BYHOUR", "BYMINUTE", "BYSECOND"];

    private static readonly (string Code, DayOfWeek Day)[] Days =
    [
        ("MO", DayOfWeek.Monday), ("TU", DayOfWeek.Tuesday), ("WE", DayOfWeek.Wednesday), ("TH", DayOfWeek.Thursday),
        ("FR", DayOfWeek.Friday), ("SA", DayOfWeek.Saturday), ("SU", DayOfWeek.Sunday),
    ];

    /// <summary>
    /// 規則可以表示時的 <see cref="CalendarRecurrenceRule"/>；否則為 <see langword="null"/>。
    /// <paramref name="form"/> 是系列開始的寫法，決定截止的表示（全天是日期，其他是確切的時刻或浮動的牆上時間）；
    /// <paramref name="local"/> 是解讀全天與浮動的系列以 UTC 寫的截止的本機時區（見 <see cref="UntilOf"/>）。
    /// </summary>
    public static CalendarRecurrenceRule? Represent(RuleValue rule, TimeForm form, DateTimeZone? local = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Parts.Any(part => !Allowed.Contains(part.Key.Trim().ToUpperInvariant()))
            || rule.Parts.GroupBy(part => part.Key.Trim().ToUpperInvariant()).Any(group => group.Count() > 1))
        {
            return null;
        }

        CalendarFrequency? frequency = rule.Get("FREQ")?.ToUpperInvariant() switch
        {
            "DAILY" => CalendarFrequency.Daily,
            "WEEKLY" => CalendarFrequency.Weekly,
            "MONTHLY" => CalendarFrequency.Monthly,
            "YEARLY" => CalendarFrequency.Yearly,
            _ => null,
        };
        if (frequency is not { } kind)
        {
            return null;
        }

        int interval = 1;
        if (rule.Get("INTERVAL") is { } intervalText && (!TryNumber(intervalText, out interval) || interval is < 1 or > MaxInterval))
        {
            return null;
        }

        int? count = null;
        if (rule.Get("COUNT") is { } countText)
        {
            if (!TryNumber(countText, out int value) || value is < 1 or > MaxCount)
            {
                return null;
            }

            count = value;
        }

        CalendarTime? until = null;
        if (rule.Get("UNTIL") is { } untilText)
        {
            if (count is not null || UntilOf(untilText, form, local) is not { } value)
            {
                return null;
            }

            until = value;
        }

        if (!TryDays(rule.Get("BYDAY"), out List<(int Ordinal, DayOfWeek Day)> days))
        {
            return null;
        }

        int? monthDay = null;
        if (rule.Get("BYMONTHDAY") is { } monthDayText)
        {
            if (!TryNumber(monthDayText, out int value) || !(value is >= 1 and <= 31 || value == -1))
            {
                return null;
            }

            monthDay = value;
        }

        int? month = null;
        if (rule.Get("BYMONTH") is { } monthText)
        {
            if (!TryNumber(monthText, out int value) || value is < 1 or > 12)
            {
                return null;
            }

            month = value;
        }

        CalendarNthWeekday? nth = days is [var single] && single.Ordinal != 0 && IsOrdinal(single.Ordinal) ? new CalendarNthWeekday(single.Ordinal, single.Day) : null;
        var result = new CalendarRecurrenceRule { Frequency = kind, Interval = interval, Count = count, Until = until };
        return kind switch
        {
            CalendarFrequency.Daily when days.Count == 0 && monthDay is null && month is null => result,
            CalendarFrequency.Weekly when days.All(day => day.Ordinal == 0) && monthDay is null && month is null => result with { Weekdays = Weekdays(days) },
            CalendarFrequency.Monthly when month is null && days.Count == 0 => result with { MonthDay = monthDay },
            CalendarFrequency.Monthly when month is null && monthDay is null && nth is not null => result with { NthWeekday = nth },
            CalendarFrequency.Yearly when month is null && monthDay is null && days.Count == 0 => result,
            CalendarFrequency.Yearly when month is not null && monthDay is not null && days.Count == 0 => result with { Month = month, MonthDay = monthDay },
            CalendarFrequency.Yearly when month is not null && monthDay is null && nth is not null => result with { Month = month, NthWeekday = nth },
            _ => null,
        };
    }

    /// <summary>
    /// 規則的檢查：值的範圍、頻率與各部分的組合（每年的月份與某日或第幾個星期幾一起有或一起沒有）、次數與截止最多一個、截止的表示與事件相符。
    /// 不合時傳回 <see langword="false"/>。
    /// </summary>
    public static bool IsValid(CalendarRecurrenceRule rule, bool allDay)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Interval is < 1 or > MaxInterval
            || rule.Count is < 1 or > MaxCount
            || (rule.Count is not null && rule.Until is not null)
            || (rule.MonthDay is { } day && !(day is >= 1 and <= 31 || day == -1))
            || (rule.NthWeekday is { } nth && !IsOrdinal(nth.Ordinal))
            || (rule.MonthDay is not null && rule.NthWeekday is not null)
            || (rule.Month is { } month && month is < 1 or > 12)
            || (rule.Until is { } until && (until.Kind == CalendarTimeKind.Date) != allDay))
        {
            return false;
        }

        return rule.Frequency switch
        {
            CalendarFrequency.Daily => rule.Weekdays == CalendarWeekdays.None && rule.MonthDay is null && rule.NthWeekday is null && rule.Month is null,
            CalendarFrequency.Weekly => rule.MonthDay is null && rule.NthWeekday is null && rule.Month is null && (int)rule.Weekdays is >= 0 and < 128,
            CalendarFrequency.Monthly => rule.Weekdays == CalendarWeekdays.None && rule.Month is null,
            _ => rule.Weekdays == CalendarWeekdays.None && (rule.Month is null) == (rule.MonthDay is null && rule.NthWeekday is null),
        };
    }

    /// <summary>
    /// 寫出規則的值：頻率、間隔（1 時不寫）、星期、某日、月份、次數或截止、一週的第一天（<paramref name="weekStart"/>，原規則有時保留）。
    /// </summary>
    public static string Format(CalendarRecurrenceRule rule, TimeForm form, string? weekStart)
    {
        ArgumentNullException.ThrowIfNull(rule);
        List<string> parts = ["FREQ=" + rule.Frequency.ToString().ToUpperInvariant()];
        if (rule.Interval != 1)
        {
            parts.Add("INTERVAL=" + rule.Interval.ToString(CultureInfo.InvariantCulture));
        }

        if (rule.Frequency == CalendarFrequency.Weekly && rule.Weekdays != CalendarWeekdays.None)
        {
            parts.Add("BYDAY=" + string.Join(',', Days.Where(day => rule.Weekdays.HasFlag(Flag(day.Day))).Select(day => day.Code)));
        }

        if (rule.NthWeekday is { } nth)
        {
            parts.Add("BYDAY=" + nth.Ordinal.ToString(CultureInfo.InvariantCulture) + Code(nth.Day));
        }

        if (rule.MonthDay is { } monthDay)
        {
            parts.Add("BYMONTHDAY=" + monthDay.ToString(CultureInfo.InvariantCulture));
        }

        if (rule.Month is { } month)
        {
            parts.Add("BYMONTH=" + month.ToString(CultureInfo.InvariantCulture));
        }

        if (rule.Count is { } count)
        {
            parts.Add("COUNT=" + count.ToString(CultureInfo.InvariantCulture));
        }

        if (rule.Until is { } until)
        {
            parts.Add("UNTIL=" + form.Until(form.Wall(until, TimeOnly.MaxValue)));
        }

        if (weekStart is not null)
        {
            parts.Add("WKST=" + weekStart);
        }

        return string.Join(';', parts);
    }

    /// <summary>兩個規則相同（截止以秒比較）；兩者都是 <see langword="null"/> 時也相同。</summary>
    public static bool Same(CalendarRecurrenceRule? a, CalendarRecurrenceRule? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Frequency == b.Frequency && a.Interval == b.Interval && a.Weekdays == b.Weekdays && a.MonthDay == b.MonthDay
            && a.NthWeekday == b.NthWeekday && a.Month == b.Month && a.Count == b.Count
            && (a.Until is null ? b.Until is null : b.Until is not null && FieldComparison.SameMoment(a.Until.Value, b.Until.Value));
    }

    /// <summary>規則的日期可以整體移動：沒有 <c>BYDAY</c> 以外跟日期有關的部分，<c>BYDAY</c> 也不帶序數。</summary>
    public static bool CanMoveDates(RuleValue rule) =>
        !DateBound.Any(rule.Has) && (!rule.Has("BYDAY") || (TryDays(rule.Get("BYDAY"), out List<(int Ordinal, DayOfWeek Day)> days) && days.All(day => day.Ordinal == 0)));

    /// <summary>規則以時、分、秒限定發生的時刻：改變開始的時刻時不能整體移動。</summary>
    public static bool BindsTime(RuleValue rule) => TimeBound.Any(rule.Has);

    /// <summary>
    /// 把 <c>BYDAY</c> 的星期往後輪轉 <paramref name="days"/> 天（例如一天時星期一變成星期二）。間隔大於一週的每週規則中，
    /// 輪轉讓部分的星期跨過一週的第一天而其他的沒有時，發生的日子無法以同一個規則表示，傳回 <see langword="null"/>。
    /// 沒有 <c>BYDAY</c> 時照原樣。
    /// </summary>
    public static RuleValue? Rotate(RuleValue rule, int days)
    {
        if (days == 0 || rule.Get("BYDAY") is not { } text)
        {
            return rule;
        }

        if (!TryDays(text, out List<(int Ordinal, DayOfWeek Day)> list) || list.Any(day => day.Ordinal != 0))
        {
            return null;
        }

        if (string.Equals(rule.Get("FREQ"), "WEEKLY", StringComparison.OrdinalIgnoreCase) && TryNumber(rule.Get("INTERVAL") ?? "1", out int interval) && interval > 1)
        {
            DayOfWeek weekStart = Days.FirstOrDefault(day => string.Equals(day.Code, rule.Get("WKST"), StringComparison.OrdinalIgnoreCase)) is { Code: not null } found ? found.Day : DayOfWeek.Monday;
            int Weeks(DayOfWeek day) => (int)Math.Floor((((int)day - (int)weekStart + 7) % 7 + days) / 7.0);
            if (list.Select(day => Weeks(day.Day)).Distinct().Count() > 1)
            {
                return null;
            }
        }

        IEnumerable<string> rotated = list.Select(day => Code((DayOfWeek)(((((int)day.Day + days) % 7) + 7) % 7)));
        return rule.With("BYDAY", string.Join(',', rotated));
    }

    /// <summary>
    /// 截止的值換成 <see cref="CalendarTime"/>：全天的系列是日期；系列代表確切時刻時是時刻（只寫日期的截止包含那一整天，沒有 <c>Z</c> 的以系列的時區解讀）；
    /// 浮動的系列是牆上時間。全天與浮動（包括無法辨識的時區）的系列以 UTC 寫的截止換到 <paramref name="local"/> 的日期或牆上時間，
    /// 與檢視的展開相同；沒有時以 UTC 解讀。值無法讀取時為 <see langword="null"/>。
    /// </summary>
    public static CalendarTime? UntilOf(string text, TimeForm form, DateTimeZone? local = null)
    {
        if (!IcalValues.TryParse(text, out DateTime wall, out bool hasTime, out bool isUtc))
        {
            return null;
        }

        if (form.Kind == TimeFormKind.Date)
        {
            return CalendarTime.OnDate(DateOnly.FromDateTime(isUtc && hasTime ? LocalWall(wall, local) : wall));
        }

        DateTime inclusive = hasTime ? wall : wall.Date.Add(new TimeSpan(23, 59, 59));
        if (isUtc)
        {
            Instant instant = Instant.FromDateTimeUtc(DateTime.SpecifyKind(wall, DateTimeKind.Utc));
            return form.Zone is { } zone
                ? CalendarTime.At(TimeZones.CalendarTimeZoneResolver.Moment(instant.InZone(zone)))
                : CalendarTime.FloatingAt(LocalWall(wall, local));
        }

        return form.Time(inclusive);
    }

    /// <summary>UTC 的時間在本機時區的牆上時間；年份在可以表示的兩端時照原樣（換算會超出範圍）。</summary>
    private static DateTime LocalWall(DateTime utc, DateTimeZone? local) =>
        utc.Year is > 1 and < 9999
            ? Instant.FromDateTimeUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).InZone(local ?? DateTimeZone.Utc).LocalDateTime.ToDateTimeUnspecified()
            : utc;

    private static bool IsOrdinal(int ordinal) => ordinal is >= 1 and <= 5 || ordinal == -1;

    private static CalendarWeekdays Weekdays(List<(int Ordinal, DayOfWeek Day)> days) =>
        days.Aggregate(CalendarWeekdays.None, (all, day) => all | Flag(day.Day));

    private static CalendarWeekdays Flag(DayOfWeek day) => (CalendarWeekdays)(1 << (int)day);

    private static string Code(DayOfWeek day) => Days.First(item => item.Day == day).Code;

    /// <summary>以逗號分隔的星期（可以帶正負的序數）；任何一個無法讀取或重複時傳回 <see langword="false"/>。沒有時是空的清單。</summary>
    private static bool TryDays(string? text, out List<(int Ordinal, DayOfWeek Day)> days)
    {
        days = [];
        if (text is null)
        {
            return true;
        }

        foreach (string item in text.Split(','))
        {
            string value = item.Trim().ToUpperInvariant();
            if (value.Length < 2 || Days.FirstOrDefault(day => value.EndsWith(day.Code, StringComparison.Ordinal)) is not { Code: not null } found)
            {
                return false;
            }

            string number = value[..^2];
            int ordinal = 0;
            if (number.Length > 0 && !int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ordinal))
            {
                return false;
            }

            if (ordinal is < -53 or > 53 || days.Contains((ordinal, found.Day)))
            {
                return false;
            }

            days.Add((ordinal, found.Day));
        }

        return days.Count > 0;
    }

    private static bool TryNumber(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
}
