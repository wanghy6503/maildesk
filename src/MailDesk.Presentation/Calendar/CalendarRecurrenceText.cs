using System.Globalization;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 重複規則（<c>RRULE</c> 的值）的摘要：每天、每週的哪幾天、每月的某一天或第幾個星期幾、每年的某一天，加上間隔、次數或結束日。
/// 摘要說不清楚的規則（例如 <c>BYSETPOS</c>、多個月份或時刻的條件）只說「依自訂的規則重複」，不猜測它的意思。
/// </summary>
public static class CalendarRecurrenceText
{
    private static readonly string[] SimpleParts = ["FREQ", "INTERVAL", "COUNT", "UNTIL", "WKST", "BYDAY", "BYMONTHDAY", "BYMONTH"];

    /// <summary>規則的摘要。</summary>
    /// <param name="rule"><c>RRULE</c> 的值（例如 <c>FREQ=WEEKLY;BYDAY=MO,WE</c>）；只有 <c>RDATE</c> 等其他方式重複時為 <see langword="null"/>。</param>
    /// <param name="start">系列的開始日（本機的日期），規則沒有寫明日期時以它補足。</param>
    /// <param name="culture">星期與日期的名稱使用的文化。</param>
    public static string Describe(string? rule, DateOnly start, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return rule is not null && TryDescribe(rule, start, culture) is { } text ? text : CalendarStrings.Get("Recurrence.Custom");
    }

    private static string? TryDescribe(string rule, DateOnly start, CultureInfo culture)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || !parts.TryAdd(part[..equals], part[(equals + 1)..]))
            {
                return null;
            }
        }

        if (parts.Keys.Any(key => !SimpleParts.Contains(key, StringComparer.OrdinalIgnoreCase)) || !parts.TryGetValue("FREQ", out string? frequency))
        {
            return null;
        }

        int interval = 1;
        if (parts.TryGetValue("INTERVAL", out string? intervalText) && (!int.TryParse(intervalText, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval < 1))
        {
            return null;
        }

        string? basic = frequency.ToUpperInvariant() switch
        {
            "DAILY" when Only(parts) => interval == 1 ? CalendarStrings.Get("Recurrence.Daily") : CalendarStrings.Format("Recurrence.EveryNDays", interval),
            "WEEKLY" when Only(parts, "BYDAY") => Weekly(parts, interval, start, culture),
            "MONTHLY" when Only(parts, "BYDAY", "BYMONTHDAY") => Monthly(parts, interval, start, culture),
            "YEARLY" when Only(parts, "BYMONTH", "BYMONTHDAY") => Yearly(parts, interval, start, culture),
            _ => null,
        };
        if (basic is null)
        {
            return null;
        }

        if (parts.TryGetValue("COUNT", out string? countText))
        {
            return int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count > 0 && !parts.ContainsKey("UNTIL")
                ? CalendarStrings.Format("Recurrence.Count", basic, count)
                : null;
        }

        if (parts.TryGetValue("UNTIL", out string? untilText))
        {
            return untilText.Length >= 8 && DateOnly.TryParseExact(untilText[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly until)
                ? CalendarStrings.Format("Recurrence.Until", basic, until.ToString("d", culture))
                : null;
        }

        return basic;
    }

    /// <summary>除了頻率、間隔、次數、結束日與一週的開始之外，只有列出的條件。</summary>
    private static bool Only(Dictionary<string, string> parts, params string[] allowed) =>
        parts.Keys.All(key => key.ToUpperInvariant() is "FREQ" or "INTERVAL" or "COUNT" or "UNTIL" or "WKST" || allowed.Contains(key, StringComparer.OrdinalIgnoreCase));

    private static string? Weekly(Dictionary<string, string> parts, int interval, DateOnly start, CultureInfo culture)
    {
        List<DayOfWeek> days = [start.DayOfWeek];
        if (parts.TryGetValue("BYDAY", out string? byDay))
        {
            days = [];
            foreach (string code in byDay.Split(','))
            {
                if (Weekday(code) is not { } day || days.Contains(day))
                {
                    return null;
                }

                days.Add(day);
            }
        }

        string names = string.Join(CalendarStrings.Get("Recurrence.ListSeparator"), days.Select(day => culture.DateTimeFormat.GetDayName(day)));
        return interval == 1 ? CalendarStrings.Format("Recurrence.Weekly", names) : CalendarStrings.Format("Recurrence.EveryNWeeks", interval, names);
    }

    private static string? Monthly(Dictionary<string, string> parts, int interval, DateOnly start, CultureInfo culture)
    {
        bool hasDay = parts.TryGetValue("BYDAY", out string? byDay);
        bool hasMonthDay = parts.TryGetValue("BYMONTHDAY", out string? byMonthDay);
        if (hasDay && hasMonthDay)
        {
            return null;
        }

        if (hasDay)
        {
            // 只描述「第幾個星期幾」的單一條件，例如 2TU（第二個星期二）與 -1FR（最後一個星期五）
            string code = byDay!;
            if (code.Contains(',', StringComparison.Ordinal) || code.Length < 3 || Weekday(code[^2..]) is not { } day
                || !int.TryParse(code[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int ordinal) || ordinal is not (>= 1 and <= 5 or -1))
            {
                return null;
            }

            string which = CalendarStrings.Get(ordinal == -1 ? "Recurrence.Ordinal.Last" : "Recurrence.Ordinal." + ordinal.ToString(CultureInfo.InvariantCulture));
            string name = culture.DateTimeFormat.GetDayName(day);
            return interval == 1
                ? CalendarStrings.Format("Recurrence.MonthlyWeekday", which, name)
                : CalendarStrings.Format("Recurrence.EveryNMonthsWeekday", interval, which, name);
        }

        int monthDay = start.Day;
        if (hasMonthDay && (!int.TryParse(byMonthDay, NumberStyles.None, CultureInfo.InvariantCulture, out monthDay) || monthDay is < 1 or > 31))
        {
            return null;
        }

        return interval == 1
            ? CalendarStrings.Format("Recurrence.MonthlyDay", monthDay)
            : CalendarStrings.Format("Recurrence.EveryNMonthsDay", interval, monthDay);
    }

    private static string? Yearly(Dictionary<string, string> parts, int interval, DateOnly start, CultureInfo culture)
    {
        int month = start.Month;
        int day = start.Day;
        if ((parts.TryGetValue("BYMONTH", out string? byMonth) && (!int.TryParse(byMonth, NumberStyles.None, CultureInfo.InvariantCulture, out month) || month is < 1 or > 12))
            || (parts.TryGetValue("BYMONTHDAY", out string? byMonthDay) && (!int.TryParse(byMonthDay, NumberStyles.None, CultureInfo.InvariantCulture, out day) || day < 1 || day > DateTime.DaysInMonth(2000, month))))
        {
            return null;
        }

        // 以閏年取得月日的寫法，2 月 29 日也有名稱
        string date = new DateOnly(2000, month, day).ToString(culture.DateTimeFormat.MonthDayPattern, culture);
        return interval == 1 ? CalendarStrings.Format("Recurrence.Yearly", date) : CalendarStrings.Format("Recurrence.EveryNYears", interval, date);
    }

    private static DayOfWeek? Weekday(string code) => code.Trim().ToUpperInvariant() switch
    {
        "SU" => DayOfWeek.Sunday,
        "MO" => DayOfWeek.Monday,
        "TU" => DayOfWeek.Tuesday,
        "WE" => DayOfWeek.Wednesday,
        "TH" => DayOfWeek.Thursday,
        "FR" => DayOfWeek.Friday,
        "SA" => DayOfWeek.Saturday,
        _ => null,
    };
}
