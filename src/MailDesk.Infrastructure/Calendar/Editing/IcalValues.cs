using System.Globalization;
using System.Text;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>iCalendar 的值的讀寫：日期與時間、期間、文字的跳脫、參數值與時間戳記。</summary>
internal static class IcalValues
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// 讀取日期（八位數字）或日期時間（八位數字、<c>T</c>、六位數字，結尾可以有 <c>Z</c>）。
    /// 前後的空白、少了秒數、帶連字號等寫法與程式庫一樣不接受。
    /// </summary>
    public static bool TryParse(string text, out DateTime wall, out bool hasTime, out bool isUtc)
    {
        ArgumentNullException.ThrowIfNull(text);
        wall = default;
        hasTime = false;
        isUtc = false;
        ReadOnlySpan<char> value = text.AsSpan();
        if (value.Length == 8)
        {
            if (!TryDate(value, out DateOnly day))
            {
                return false;
            }

            wall = day.ToDateTime(TimeOnly.MinValue);
            return true;
        }

        if (value.Length is not (15 or 16) || value[8] is not ('T' or 't') || (value.Length == 16 && value[15] is not ('Z' or 'z')))
        {
            return false;
        }

        if (!TryDate(value[..8], out DateOnly date)
            || !TryNumber(value.Slice(9, 2), out int hour) || hour > 23
            || !TryNumber(value.Slice(11, 2), out int minute) || minute > 59
            || !TryNumber(value.Slice(13, 2), out int second) || second > 59)
        {
            return false;
        }

        wall = date.ToDateTime(new TimeOnly(hour, minute, second));
        hasTime = true;
        isUtc = value.Length == 16;
        return true;
    }

    public static string Date(DateOnly date) => date.ToString("yyyyMMdd", Invariant);

    public static string Wall(DateTime wall) => wall.ToString("yyyyMMdd'T'HHmmss", Invariant);

    public static string Utc(DateTime utc) => utc.ToString("yyyyMMdd'T'HHmmss'Z'", Invariant);

    /// <summary>時間戳記：UTC，精確到秒。</summary>
    public static string Stamp(DateTimeOffset now) => Utc(now.UtcDateTime);

    /// <summary>
    /// 名目上的長度（提醒的 <c>TRIGGER</c> 與全天事件的 <c>DURATION</c>）：整週寫成週，其他寫成天數與時、分、秒；零寫成 <c>PT0S</c>。
    /// </summary>
    public static string Nominal(TimeSpan span)
    {
        if (span == TimeSpan.Zero)
        {
            return "PT0S";
        }

        TimeSpan value = span.Duration();
        var text = new StringBuilder(span < TimeSpan.Zero ? "-P" : "P");
        if (value.Ticks % TimeSpan.TicksPerDay == 0 && value.Days % 7 == 0)
        {
            return text.Append(Invariant, $"{value.Days / 7}W").ToString();
        }

        if (value.Days > 0)
        {
            text.Append(Invariant, $"{value.Days}D");
        }

        AppendTime(text, value.Hours, value.Minutes, value.Seconds);
        return text.ToString();
    }

    /// <summary>確切的長度（計時事件的 <c>DURATION</c>）：只用時、分、秒，跨日光節約時間的日子仍是同樣的長度。</summary>
    public static string Exact(TimeSpan span)
    {
        long seconds = (long)Math.Floor(Math.Abs(span.TotalSeconds));
        if (seconds == 0)
        {
            return "PT0S";
        }

        var text = new StringBuilder(span < TimeSpan.Zero ? "-P" : "P");
        AppendTime(text, seconds / 3600, seconds / 60 % 60, seconds % 60);
        return text.ToString();
    }

    /// <summary>
    /// 文字值的還原：<c>\\</c>、<c>\;</c>、<c>\,</c>、<c>\n</c>（或 <c>\N</c>）是跳脫，其他反斜線照原樣保留（與程式庫相同）。
    /// </summary>
    public static string Unescape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        var text = new StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character == '\\' && index + 1 < value.Length)
            {
                char next = value[index + 1];
                switch (next)
                {
                    case '\\' or ';' or ',':
                        text.Append(next);
                        index++;
                        continue;
                    case 'n' or 'N':
                        text.Append('\n');
                        index++;
                        continue;
                }
            }

            text.Append(character);
        }

        return text.ToString();
    }

    /// <summary>文字值的跳脫：反斜線、分號、逗號與換行；換行先統一為 LF。</summary>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = new StringBuilder(text.Length + 8);
        foreach (char character in text.ReplaceLineEndings("\n"))
        {
            _ = character switch
            {
                '\\' => value.Append("\\\\"),
                ';' => value.Append("\\;"),
                ',' => value.Append("\\,"),
                '\n' => value.Append("\\n"),
                _ => value.Append(character),
            };
        }

        return value.ToString();
    }

    /// <summary>
    /// 參數值（例如 <c>CN</c>）：控制字元去掉、雙引號換成單引號（參數值中不能有雙引號），含有 <c>:</c>、<c>;</c>、<c>,</c> 時加上引號。
    /// </summary>
    public static string Parameter(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string cleaned = string.Concat(value.Where(character => !char.IsControl(character))).Replace('"', '\'');
        return IcalLine.QuotedIfNeeded(cleaned);
    }

    /// <summary><c>mailto:</c> 網址中的位址（解碼、去掉前後空白）；不是 <c>mailto:</c> 或沒有 <c>@</c> 時是空字串。</summary>
    public static string MailtoAddress(string? value)
    {
        string text = value?.Trim() ?? string.Empty;
        if (!text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string address;
        try
        {
            address = Uri.UnescapeDataString(text["mailto:".Length..]).Trim();
        }
        catch (UriFormatException)
        {
            return string.Empty;
        }

        return address.Contains('@', StringComparison.Ordinal) ? address : string.Empty;
    }

    private static void AppendTime(StringBuilder text, long hours, long minutes, long seconds)
    {
        if (hours == 0 && minutes == 0 && seconds == 0)
        {
            return;
        }

        text.Append('T');
        if (hours > 0)
        {
            text.Append(Invariant, $"{hours}H");
        }

        if (minutes > 0)
        {
            text.Append(Invariant, $"{minutes}M");
        }

        if (seconds > 0)
        {
            text.Append(Invariant, $"{seconds}S");
        }
    }

    private static bool TryDate(ReadOnlySpan<char> value, out DateOnly date)
    {
        date = default;
        if (!TryNumber(value[..4], out int year) || !TryNumber(value.Slice(4, 2), out int month) || !TryNumber(value.Slice(6, 2), out int day))
        {
            return false;
        }

        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateOnly(year, month, day);
        return true;
    }

    private static bool TryNumber(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        foreach (char digit in digits)
        {
            if (digit is < '0' or > '9')
            {
                return false;
            }

            value = (value * 10) + (digit - '0');
        }

        return true;
    }
}
