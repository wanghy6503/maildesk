using System.Globalization;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 依時區資料庫產生 <c>VTIMEZONE</c>：伺服器與其他用戶端不一定有時區資料庫，寫出的 <c>TZID</c> 都要有定義。
/// </summary>
/// <remarks>
/// 程式庫提供的產生方式只以涵蓋期間之後的規則推出每年的規則，期間中規則改變過的時區（例如廢除了日光節約時間的地區）會得到錯誤的位移，
/// 所以這裡直接以資料庫的轉換點寫出觀測：期間開始時已經生效的位移一個，加上期間中的每一次轉換各一個（開始時間是轉換前的牆上時間）。
/// 期間最多 50 年，觀測的數量在讀取端會採用的範圍內。
/// </remarks>
internal static class TimeZoneDefinitions
{
    /// <summary>一份定義涵蓋的最多年數。</summary>
    public const int MaxYears = 50;

    /// <summary>
    /// <paramref name="tzid"/> 的定義，涵蓋 <paramref name="fromYear"/> 到 <paramref name="toYear"/>（含）；名稱不是資料庫的時區或是 UTC 時為 <see langword="null"/>。
    /// </summary>
    public static IcalBlock? Generate(string tzid, int fromYear, int toYear)
    {
        ArgumentNullException.ThrowIfNull(tzid);
        if (TimeZoneNames.FromDatabase(tzid) is not { } zone || zone == DateTimeZone.Utc)
        {
            return null;
        }

        fromYear = Math.Clamp(fromYear, 2, 9997);
        toYear = Math.Clamp(Math.Max(toYear, fromYear), fromYear, Math.Min(9997, fromYear + MaxYears));
        Instant start = zone.AtLeniently(new LocalDateTime(fromYear, 1, 1, 0, 0)).ToInstant();
        Instant end = zone.AtLeniently(new LocalDateTime(toYear + 1, 1, 1, 0, 0)).ToInstant();

        List<IcalNode> items = [IcalLine.Compose(["TZID"], tzid)];
        ZoneInterval first = zone.GetZoneInterval(start);
        items.Add(Observance(first, new LocalDateTime(fromYear, 1, 1, 0, 0), first.WallOffset));
        Offset before = first.WallOffset;
        foreach (ZoneInterval interval in zone.GetZoneIntervals(start, end))
        {
            if (!interval.HasStart || interval.Start <= start)
            {
                continue;
            }

            items.Add(Observance(interval, interval.Start.WithOffset(before).LocalDateTime, before));
            before = interval.WallOffset;
        }

        return EventAlarms.Component("VTIMEZONE", [.. items]);
    }

    /// <summary>
    /// 確保 <paramref name="root"/> 有 <paramref name="tzid"/> 的定義（以正規化的名稱比對）：沒有時加入產生的定義，放在第一個不是時區的元件之前。
    /// 名稱不是資料庫的時區時不做任何事（檔內自訂的時區本來就在檔案中）。
    /// </summary>
    public static void Ensure(IcalBlock root, string tzid, int fromYear, int toYear)
    {
        string name = TimeZoneNames.Normalize(tzid);
        bool present = root.Blocks.Any(block => block.Is("VTIMEZONE") && block.Lines.FirstOrDefault(line => line.Is("TZID"))?.Value is { } id && TimeZoneNames.Normalize(id) == name);
        if (present || Generate(IcalLine.ParameterValue("TZID=" + tzid), fromYear, toYear) is not { } definition)
        {
            return;
        }

        int index = root.Items.FindIndex(item => item is IcalBlock block && !block.Is("VTIMEZONE"));
        root.Items.Insert(index < 0 ? root.Items.Count : index, definition);
    }

    /// <summary>
    /// 定義要涵蓋的年份：事件的開始到結束的年份；有規則時延伸到 <c>UNTIL</c> 的年份、依 <c>COUNT</c> 估計的年份（以頻率與間隔估計最晚的一次），
    /// 沒有結束的規則再加 2 年。
    /// </summary>
    public static (int From, int To) Coverage(int fromYear, int toYear, IEnumerable<string> rules)
    {
        int to = Math.Max(fromYear, toYear);
        foreach (string value in rules)
        {
            RuleValue rule = RuleValue.Parse(value);
            if (rule.Get("UNTIL") is { } until && IcalValues.TryParse(until, out DateTime wall, out _, out _))
            {
                to = Math.Max(to, wall.Year);
            }
            else if (rule.Get("COUNT") is { } countText && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
            {
                int interval = int.TryParse(rule.Get("INTERVAL") ?? "1", NumberStyles.Integer, CultureInfo.InvariantCulture, out int step) ? Math.Max(1, step) : 1;
                double days = rule.Get("FREQ")?.ToUpperInvariant() switch
                {
                    "YEARLY" => 366,
                    "MONTHLY" => 31,
                    "WEEKLY" => 7,
                    _ => 1,
                };
                to = Math.Max(to, fromYear + (int)Math.Min(MaxYears, Math.Ceiling((double)Math.Max(0, count) * interval * days / 365)) + 1);
            }
            else
            {
                to = Math.Max(to, fromYear + 2);
            }
        }

        return (fromYear, to);
    }

    private static IcalBlock Observance(ZoneInterval interval, LocalDateTime onset, Offset from)
    {
        List<IcalNode> lines =
        [
            IcalLine.Compose(["DTSTART"], IcalValues.Wall(onset.ToDateTimeUnspecified())),
            IcalLine.Compose(["TZOFFSETFROM"], OffsetText(from)),
            IcalLine.Compose(["TZOFFSETTO"], OffsetText(interval.WallOffset)),
        ];
        if (!string.IsNullOrWhiteSpace(interval.Name))
        {
            lines.Add(IcalLine.Compose(["TZNAME"], IcalValues.Escape(interval.Name)));
        }

        return EventAlarms.Component(interval.Savings != Offset.Zero ? "DAYLIGHT" : "STANDARD", [.. lines]);
    }

    /// <summary>位移：<c>+hhmm</c>，有秒數時 <c>+hhmmss</c>。</summary>
    private static string OffsetText(Offset offset)
    {
        int seconds = Math.Abs(offset.Seconds);
        string sign = offset.Seconds < 0 ? "-" : "+";
        string text = string.Create(CultureInfo.InvariantCulture, $"{sign}{seconds / 3600:00}{seconds / 60 % 60:00}");
        return seconds % 60 == 0 ? text : text + (seconds % 60).ToString("00", CultureInfo.InvariantCulture);
    }
}
