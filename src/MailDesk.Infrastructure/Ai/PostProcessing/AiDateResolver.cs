using System.Globalization;
using System.Text.RegularExpressions;

namespace MailDesk.Infrastructure.Ai.PostProcessing;

/// <summary>
/// 以郵件的日期為基準，把模型抄錄的期限原文解析成確定到日的日期；無法確定到日時是 <see langword="null"/>（未提供明確日期）。
/// </summary>
/// <remarks>
/// <para>依序嘗試下列各層，前一層有任何結果就不看後面的層：</para>
/// <list type="number">
/// <item>明確的日期：ISO（<c>2026-12-10</c>、<c>2026/12/10</c>）、中文（<c>12月10日</c>、<c>12月10號</c>、<c>2026年12月10日</c>、
/// 中文數字的<c>十二月十日</c>、<c>下個月10號</c>）、斜線（<c>12/10</c> 是月／日，第一個數字大於 12 時是日／月，可以帶年）、
/// 英文（<c>Dec 10</c>、<c>December 10th, 2026</c>、<c>10 Dec</c>）。沒有年份時取最接近基準日的那一年（所以年底提到的一月是明年）。</item>
/// <item>相對的日子：今天、明天、後天、大後天、昨天、<c>N天後</c>、<c>N天內</c>（中文數字亦可），以及 <c>today</c>、<c>tomorrow</c>、
/// <c>day after tomorrow</c>、<c>in N days</c>、<c>within N days</c>。</item>
/// <item>星期（一週從星期一開始）：<c>下週三</c>、<c>next Wednesday</c> 是下一週的星期三；<c>這週五</c>、<c>本週五</c>、<c>this Friday</c> 是本週的星期五；
/// <c>下下週</c>再加一週；<c>上週</c>、<c>last</c> 是上一週；只有星期（<c>週五</c>、<c>Friday</c>、<c>coming Friday</c>）是基準日當天或之後最近的那一天，
/// 但文字中另有 <c>next week</c> 時是下一週的那一天。</item>
/// <item>以上都沒有時，<c>EOD</c>、<c>end of day</c>、<c>COB</c> 是基準日當天。</item>
/// </list>
/// <para>
/// 同一層出現兩個不同的日期（例如 <c>12/10 or 12/11</c>）、日期不存在（<c>2月30日</c>），或只到週或月（<c>next week</c>、<c>12月</c>、<c>ASAP</c>），
/// 都無法確定到日，結果是 <see langword="null"/>。時間（<c>下午3點</c>、<c>5pm</c>）不影響日期。
/// </para>
/// </remarks>
public static partial class AiDateResolver
{
    private const string Months = "jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";

    private const string Weekdays = "monday|tuesday|wednesday|thursday|friday|saturday|sunday|mon|tues|tue|wed|thurs|thur|thu|fri|sat|sun";

    /// <summary>解析期限的原文。</summary>
    /// <param name="text">期限的原文（模型抄錄的文字）。</param>
    /// <param name="baseDate">基準日：來源郵件的日期（以使用者的時區）。</param>
    public static DateOnly? Resolve(string? text, DateOnly baseDate)
    {
        string normalized = ChineseNumber().Replace(AiTextMatch.Normalize(text), match => ChineseValue(match.Value).ToString(CultureInfo.InvariantCulture));
        if (normalized.Length == 0)
        {
            return null;
        }

        if (Single(AbsoluteDates(normalized, baseDate), out DateOnly? absolute))
        {
            return absolute;
        }

        if (Single(RelativeDays(normalized, baseDate), out DateOnly? relative))
        {
            return relative;
        }

        if (Single(WeekdayDates(normalized, baseDate), out DateOnly? weekday))
        {
            return weekday;
        }

        // 「EOD」只有在沒有其他日期時才是今天（「EOD Friday」是星期五）
        return EndOfDay().IsMatch(normalized) ? baseDate : null;
    }

    /// <summary>
    /// 一層的結果：沒有任何候選時為否（看下一層）；有候選時為是，全部相同而且都有效時是那個日期，否則是 <see langword="null"/>。
    /// </summary>
    private static bool Single(List<DateOnly?> candidates, out DateOnly? date)
    {
        date = null;
        if (candidates.Count == 0)
        {
            return false;
        }

        if (candidates.All(candidate => candidate is not null) && candidates.Distinct().Count() == 1)
        {
            date = candidates[0];
        }

        return true;
    }

    private static List<DateOnly?> AbsoluteDates(string text, DateOnly baseDate)
    {
        var dates = new List<DateOnly?>();
        foreach (Match match in IsoDate().Matches(text))
        {
            dates.Add(Create(Number(match.Groups[1]), Number(match.Groups[2]), Number(match.Groups[3])));
        }

        foreach (Match match in ChineseDate().Matches(text))
        {
            dates.Add(match.Groups[1].Success
                ? Create(Number(match.Groups[1]), Number(match.Groups[2]), Number(match.Groups[3]))
                : Nearest(Number(match.Groups[2]), Number(match.Groups[3]), baseDate));
        }

        foreach (Match match in RelativeMonthDate().Matches(text))
        {
            DateOnly month = new DateOnly(baseDate.Year, baseDate.Month, 1).AddMonths(match.Groups[1].Value.Length > 0 && match.Groups[1].Value[0] == '\u4E0B' ? 1 : 0);
            dates.Add(Create(month.Year, month.Month, Number(match.Groups[2])));
        }

        foreach (Match match in SlashDate().Matches(text))
        {
            int first = Number(match.Groups[1]);
            int second = Number(match.Groups[2]);
            (int month, int day) = first > 12 && second <= 12 ? (second, first) : (first, second);
            dates.Add(match.Groups[3].Success ? Create(Year(match.Groups[3]), month, day) : Nearest(month, day, baseDate));
        }

        foreach (Match match in EnglishMonthFirst().Matches(text))
        {
            int month = MonthNumber(match.Groups[1].Value);
            int day = Number(match.Groups[2]);
            dates.Add(match.Groups[3].Success ? Create(Number(match.Groups[3]), month, day) : Nearest(month, day, baseDate));
        }

        foreach (Match match in EnglishDayFirst().Matches(text))
        {
            int month = MonthNumber(match.Groups[2].Value);
            int day = Number(match.Groups[1]);
            dates.Add(match.Groups[3].Success ? Create(Number(match.Groups[3]), month, day) : Nearest(month, day, baseDate));
        }

        return dates;
    }

    private static List<DateOnly?> RelativeDays(string text, DateOnly baseDate)
    {
        var dates = new List<DateOnly?>();
        foreach (Match match in RelativeDay().Matches(text))
        {
            int offset = match.Groups["n"].Success ? Number(match.Groups["n"])
                : match.Value switch
                {
                    "day after tomorrow" or "\u5F8C\u5929" or "\u540E\u5929" => 2,
                    "\u5927\u5F8C\u5929" or "\u5927\u540E\u5929" => 3,
                    "tomorrow" or "\u660E\u5929" or "\u660E\u65E5" => 1,
                    "yesterday" or "\u6628\u5929" => -1,
                    _ => 0,
                };
            dates.Add(offset is >= -1 and <= 366 ? baseDate.AddDays(offset) : null);
        }

        return dates;
    }

    private static List<DateOnly?> WeekdayDates(string text, DateOnly baseDate)
    {
        var dates = new List<DateOnly?>();
        int today = Index(baseDate);
        DateOnly monday = baseDate.AddDays(-today);
        bool nextWeek = text.Contains("next week", StringComparison.Ordinal);
        foreach (Match match in EnglishWeekday().Matches(text))
        {
            int day = EnglishWeekdayIndex(match.Groups[2].Value);
            string modifier = match.Groups[1].Value;
            dates.Add(modifier switch
            {
                "next" => monday.AddDays(7 + day),
                "this" => monday.AddDays(day),
                "last" => monday.AddDays(-7 + day),
                _ when nextWeek => monday.AddDays(7 + day),
                _ => baseDate.AddDays((day - today + 7) % 7),
            });
        }

        foreach (Match match in ChineseWeekday().Matches(text))
        {
            int day = ChineseWeekdayIndex(match.Groups[2].Value[0]);
            dates.Add(match.Groups[1].Value switch
            {
                "\u4E0B\u4E0B" => monday.AddDays(14 + day),
                "\u4E0B" => monday.AddDays(7 + day),
                "\u9019" or "\u8FD9" or "\u672C" => monday.AddDays(day),
                "\u4E0A" => monday.AddDays(-7 + day),
                _ => baseDate.AddDays((day - today + 7) % 7),
            });
        }

        return dates;
    }

    /// <summary>星期一是 0、星期日是 6。</summary>
    private static int Index(DateOnly date) => ((int)date.DayOfWeek + 6) % 7;

    private static int EnglishWeekdayIndex(string name) => name[..2] switch
    {
        "mo" => 0,
        "tu" => 1,
        "we" => 2,
        "th" => 3,
        "fr" => 4,
        "sa" => 5,
        _ => 6,
    };

    // 一二三四五六日天，或已轉成的數字 1 ～ 7
    private static int ChineseWeekdayIndex(char c) => c switch
    {
        '\u4E00' or '1' => 0,
        '\u4E8C' or '2' => 1,
        '\u4E09' or '3' => 2,
        '\u56DB' or '4' => 3,
        '\u4E94' or '5' => 4,
        '\u516D' or '6' => 5,
        _ => 6,
    };

    private static int MonthNumber(string name) => name[..3] switch
    {
        "jan" => 1,
        "feb" => 2,
        "mar" => 3,
        "apr" => 4,
        "may" => 5,
        "jun" => 6,
        "jul" => 7,
        "aug" => 8,
        "sep" => 9,
        "oct" => 10,
        "nov" => 11,
        _ => 12,
    };

    /// <summary>沒有年份的月日：取基準日的前一年、同一年與下一年中最接近基準日的有效日期（同樣接近時取之後的）。</summary>
    private static DateOnly? Nearest(int month, int day, DateOnly baseDate)
    {
        DateOnly? best = null;
        int bestDistance = int.MaxValue;
        for (int year = baseDate.Year - 1; year <= baseDate.Year + 1; year++)
        {
            if (Create(year, month, day) is not { } candidate)
            {
                continue;
            }

            int distance = Math.Abs(candidate.DayNumber - baseDate.DayNumber);
            if (distance < bestDistance || (distance == bestDistance && candidate > baseDate))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static DateOnly? Create(int year, int month, int day) =>
        year is >= 1900 and <= 2200 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    private static int Number(Group group) => int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : -1;

    private static int Year(Group group)
    {
        int year = Number(group);
        return group.Value.Length == 2 ? 2000 + year : year;
    }

    /// <summary>
    /// 中文數字的值：有「十」時是十位與個位（十二 = 12、二十 = 20、二十一 = 21），否則逐位讀（二〇二六 = 2026、兩 = 2）。
    /// </summary>
    private static int ChineseValue(string text)
    {
        int ten = text.IndexOf('\u5341', StringComparison.Ordinal);
        if (ten < 0)
        {
            int value = 0;
            foreach (char c in text)
            {
                value = (value * 10) + Digit(c);
            }

            return value;
        }

        int tens = ten == 0 ? 1 : ChineseValue(text[..ten]);
        int ones = ten == text.Length - 1 ? 0 : ChineseValue(text[(ten + 1)..]);
        return (tens * 10) + ones;
    }

    // 〇零一二兩两三四五六七八九
    private static int Digit(char c) => c switch
    {
        '\u4E00' => 1,
        '\u4E8C' or '\u5169' or '\u4E24' => 2,
        '\u4E09' => 3,
        '\u56DB' => 4,
        '\u4E94' => 5,
        '\u516D' => 6,
        '\u4E03' => 7,
        '\u516B' => 8,
        '\u4E5D' => 9,
        _ => 0,
    };

    // 中文數字，後面接年、月、日、號、号、天：〇零一二兩两三四五六七八九十
    [GeneratedRegex(@"[\u3007\u96F6\u4E00\u4E8C\u5169\u4E24\u4E09\u56DB\u4E94\u516D\u4E03\u516B\u4E5D\u5341]+(?=\s?[\u5E74\u6708\u65E5\u865F\u53F7\u5929])", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseNumber();

    [GeneratedRegex(@"(?<!\d)(\d{4})\s?[-/.]\s?(\d{1,2})\s?[-/.]\s?(\d{1,2})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();

    // （年）月日：2026年12月10日、12月10日、12月10號、12月10
    [GeneratedRegex(@"(?:(?<!\d)(\d{4})\s?\u5E74\s?)?(?<![\d\u500B\u4E2A])(\d{1,2})\s?\u6708\s?(\d{1,2})(?!\d)\s?(?:\u65E5|\u865F|\u53F7)?", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseDate();

    // 下個月、下个月、下月、本月、這個月、这个月 + 日：下個月10號
    [GeneratedRegex(@"(\u4E0B\u500B|\u4E0B\u4E2A|\u4E0B|\u672C|\u9019\u500B|\u8FD9\u4E2A)\u6708\s?(\d{1,2})\s?(?:\u65E5|\u865F|\u53F7)", RegexOptions.CultureInvariant)]
    private static partial Regex RelativeMonthDate();

    [GeneratedRegex(@"(?<![\d/.:])(\d{1,2})/(\d{1,2})(?:/(\d{4}|\d{2}))?(?![\d/:])", RegexOptions.CultureInvariant)]
    private static partial Regex SlashDate();

    [GeneratedRegex(@"\b(" + Months + @")\b\.?\s?(\d{1,2})(?:st|nd|rd|th)?\b(?:\s?,?\s?(\d{4})\b)?", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishMonthFirst();

    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)?\s(?:of\s)?(" + Months + @")\b\.?(?:\s?,?\s?(\d{4})\b)?", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishDayFirst();

    // 較長的寫法在前，例如「day after tomorrow」先於「tomorrow」、「大後天」先於「後天」：
    // 今天、今日、今晚、明天、明日、大後天、大后天、後天、后天、昨天；N天（後、后、內、内）、N日（後、后、內、内）
    [GeneratedRegex(
        @"day after tomorrow|\btomorrow\b|\btoday\b|\btonight\b|\byesterday\b"
        + @"|\bin (?<n>\d{1,3}) days?\b|\bwithin (?<n>\d{1,3}) days?\b|\b(?<n>\d{1,3}) days? (?:from now|later)\b"
        + @"|\u5927\u5F8C\u5929|\u5927\u540E\u5929|\u5F8C\u5929|\u540E\u5929|\u4ECA\u5929|\u4ECA\u65E5|\u4ECA\u665A|\u660E\u5929|\u660E\u65E5|\u6628\u5929"
        + @"|(?<n>\d{1,3})\s?\u5929|(?<n>\d{1,3})\s?\u65E5\s?(?=[\u5F8C\u540E\u5167\u5185])",
        RegexOptions.CultureInvariant)]
    private static partial Regex RelativeDay();

    [GeneratedRegex(@"\beod\b|\bend of (?:the )?(?:business )?day\b|\bcob\b|\bclose of business\b", RegexOptions.CultureInvariant)]
    private static partial Regex EndOfDay();

    [GeneratedRegex(@"\b(?:(next|this|coming|last)\s)?(" + Weekdays + @")\b", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishWeekday();

    // （下下、下、這、这、本、上）（個、个）（週、周、星期、禮拜、礼拜）（一 ～ 六、日、天、1 ～ 7）
    [GeneratedRegex(
        @"(\u4E0B\u4E0B|\u4E0B|\u9019|\u8FD9|\u672C|\u4E0A)?\s?(?:\u500B|\u4E2A)?\s?(?:\u9031|\u5468|\u661F\u671F|\u79AE\u62DC|\u793C\u62DC)\s?([\u4E00\u4E8C\u4E09\u56DB\u4E94\u516D\u65E5\u59291-7])",
        RegexOptions.CultureInvariant)]
    private static partial Regex ChineseWeekday();
}
