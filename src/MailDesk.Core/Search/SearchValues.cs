using System.Globalization;

namespace MailDesk.Core.Search;

/// <summary><c>after:</c>、<c>before:</c> 的日期是哪一種寫法。</summary>
public enum SearchDateKind
{
    /// <summary>明確的日期（<c>YYYY-MM-DD</c> 或 <c>YYYY/MM/DD</c>）。</summary>
    Date,

    /// <summary><c>today</c>：查詢執行時本機時區的今天。</summary>
    Today,

    /// <summary><c>yesterday</c>：查詢執行時本機時區的昨天。</summary>
    Yesterday,
}

/// <summary><c>after:</c>、<c>before:</c> 的值。</summary>
/// <param name="Kind">寫法。</param>
/// <param name="Date">明確的日期；其他寫法是 <c>default</c>。</param>
public readonly record struct SearchDate(SearchDateKind Kind, DateOnly Date)
{
    /// <summary>以 <paramref name="today"/>（本機時區的今天）為準的日期。</summary>
    public DateOnly Resolve(DateOnly today) => Kind switch
    {
        SearchDateKind.Today => today,
        SearchDateKind.Yesterday => today == DateOnly.MinValue ? today : today.AddDays(-1),
        _ => Date,
    };
}

/// <summary>相對時間的單位。</summary>
public enum SearchTimeUnit
{
    Day,
    Week,
    Month,
    Year,
}

/// <summary><c>newer_than:</c>、<c>older_than:</c> 的值：從今天往前推算的時間。</summary>
/// <param name="Amount">數量，不小於 0。</param>
/// <param name="Unit">單位。</param>
public readonly record struct SearchRelativeTime(int Amount, SearchTimeUnit Unit)
{
    /// <summary>
    /// 從 <paramref name="today"/> 往前推算後的那一天：天與週以日數計算，月與年以月曆計算（3 月 31 日往前一個月是 2 月的最後一天）；
    /// 早於 <see cref="DateOnly.MinValue"/> 時取它。
    /// </summary>
    public DateOnly Start(DateOnly today)
    {
        try
        {
            return Unit switch
            {
                SearchTimeUnit.Day => today.AddDays(-Amount),
                SearchTimeUnit.Week => today.AddDays(checked(-7 * Amount)),
                SearchTimeUnit.Month => today.AddMonths(-Amount),
                _ => today.AddYears(-Amount),
            };
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException)
        {
            return DateOnly.MinValue;
        }
    }
}

/// <summary>結構化詞項的值的解析，以及時間條件的界線。都是純粹的計算，不讀取現在時間。</summary>
public static class SearchValues
{
    /// <summary>
    /// 解析 <c>after:</c>、<c>before:</c> 的值：<c>YYYY-MM-DD</c> 或 <c>YYYY/MM/DD</c>（月與日可以是一或兩位數，前後的分隔字元必須相同，
    /// 必須是存在的日期），或 <c>today</c>、<c>yesterday</c>（不分大小寫）。前後的空白不計。
    /// </summary>
    public static bool TryParseDate(string value, out SearchDate date)
    {
        ArgumentNullException.ThrowIfNull(value);
        date = default;
        string text = value.Trim();
        if (text.Equals("today", StringComparison.OrdinalIgnoreCase))
        {
            date = new SearchDate(SearchDateKind.Today, default);
            return true;
        }

        if (text.Equals("yesterday", StringComparison.OrdinalIgnoreCase))
        {
            date = new SearchDate(SearchDateKind.Yesterday, default);
            return true;
        }

        if (text.Length < 8 || text.Length > 10 || !Digits(text, 0, 4) || text[4] is not ('-' or '/'))
        {
            return false;
        }

        char separator = text[4];
        int second = text.IndexOf(separator, 5);
        if (second < 0
            || !Digits(text, 5, second - 5) || second - 5 is < 1 or > 2
            || !Digits(text, second + 1, text.Length - second - 1) || text.Length - second - 1 is < 1 or > 2)
        {
            return false;
        }

        int year = int.Parse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture);
        int month = int.Parse(text.AsSpan(5, second - 5), NumberStyles.None, CultureInfo.InvariantCulture);
        int day = int.Parse(text.AsSpan(second + 1), NumberStyles.None, CultureInfo.InvariantCulture);
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new SearchDate(SearchDateKind.Date, new DateOnly(year, month, day));
        return true;
    }

    /// <summary>解析 <c>newer_than:</c>、<c>older_than:</c> 的值：非負整數加 <c>d</c>、<c>w</c>、<c>m</c>、<c>y</c>（不分大小寫）。</summary>
    public static bool TryParseRelativeTime(string value, out SearchRelativeTime time)
    {
        ArgumentNullException.ThrowIfNull(value);
        time = default;
        string text = value.Trim();
        if (text.Length < 2 || !Digits(text, 0, text.Length - 1))
        {
            return false;
        }

        SearchTimeUnit? unit = char.ToLowerInvariant(text[^1]) switch
        {
            'd' => SearchTimeUnit.Day,
            'w' => SearchTimeUnit.Week,
            'm' => SearchTimeUnit.Month,
            'y' => SearchTimeUnit.Year,
            _ => null,
        };
        if (unit is null || !int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int amount))
        {
            return false;
        }

        time = new SearchRelativeTime(amount, unit.Value);
        return true;
    }

    /// <summary>
    /// 解析 <c>larger:</c>、<c>smaller:</c> 的值：非負整數的位元組數，可加 <c>k</c> 或 <c>m</c>（不分大小寫，1,024 的倍數）。
    /// 超出 64 位元整數的值無效。
    /// </summary>
    public static bool TryParseSize(string value, out long bytes)
    {
        ArgumentNullException.ThrowIfNull(value);
        bytes = 0;
        string text = value.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        long multiplier = char.ToLowerInvariant(text[^1]) switch
        {
            'k' => 1024,
            'm' => 1024 * 1024,
            _ => 1,
        };
        int digits = multiplier == 1 ? text.Length : text.Length - 1;
        if (digits == 0 || !Digits(text, 0, digits)
            || !long.TryParse(text.AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out long amount)
            || amount > long.MaxValue / multiplier)
        {
            return false;
        }

        bytes = amount * multiplier;
        return true;
    }

    /// <summary>
    /// <paramref name="date"/> 在 <paramref name="zone"/> 的 0 時。那個時刻因日光節約時間而不存在時，取當天第一個存在的時刻。
    /// </summary>
    public static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        // 跳過的時段最多數小時；以分鐘前進到第一個存在的時刻
        int guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60)
        {
            local = local.AddMinutes(1);
        }

        TimeSpan offset = zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    /// <summary><paramref name="now"/> 在 <paramref name="zone"/> 的日期。</summary>
    public static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }

    private static bool Digits(string text, int start, int length)
    {
        if (length <= 0 || start + length > text.Length)
        {
            return false;
        }

        foreach (char c in text.AsSpan(start, length))
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
