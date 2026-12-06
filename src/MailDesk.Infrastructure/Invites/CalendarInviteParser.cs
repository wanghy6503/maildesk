using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using MailDesk.Core.Invites;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Invites;

/// <summary>
/// 以 Ical.Net 解析郵件中的行事曆檔（iCalendar），取出卡片需要的事件資料。輸入是不可信的郵件內容：
/// 任何解析錯誤都傳回 <see langword="null"/>（不顯示卡片），不擲出例外；重複規則只做摘要、不展開，所以不會因規則而耗盡時間。
/// </summary>
/// <remarks>
/// 時區的解析順序：先當作 IANA 名稱，再當作 Windows 名稱（以 CLDR 的對照轉為 IANA），最後以檔案中同名的 <c>VTIMEZONE</c>
/// 計算位移；都不成立時當作本機時間（浮動）。檔案中的 <c>VTIMEZONE</c> 可能過時或寫錯，所以已知的名稱一律以時區資料庫為準。
/// </remarks>
public static partial class CalendarInviteParser
{
    /// <summary>可以解析的最大字元數；邀請通常只有幾 KB，更大的內容不解析。</summary>
    public const int MaxLength = 1_000_000;

    /// <summary>計算 <c>VTIMEZONE</c> 的位移時，每個觀測規則最多看幾次發生。</summary>
    private const int MaxOnsets = 8;

    /// <summary>
    /// 解析行事曆檔，傳回代表的事件：第一個有 <c>UID</c> 與開始時間的事件所屬的 <c>UID</c> 中，整個系列優先。
    /// </summary>
    /// <param name="text">行事曆檔的文字。</param>
    /// <param name="local">本機時區：浮動時間與重複期限的日期以它換算。</param>
    /// <returns>事件；文字是空的、超過 <see cref="MaxLength"/>、無法解析或沒有符合的事件時為 <see langword="null"/>。</returns>
    public static CalendarInvite? Parse(string text, TimeZoneInfo local)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(local);
        if (text.Length == 0 || text.Length > MaxLength)
        {
            return null;
        }

        // Ical.Net 為沒有 UID 的事件自動產生一個亂數的 UID：沒有 UID 的檔案無法比對版本，也無法回覆，視為無法解析
        if (!HasUid(text))
        {
            return null;
        }

        try
        {
            return Calendar.Load(text) is { } calendar ? Read(calendar, local, HasStamp(text)) : null;
        }
        catch (Exception exception) when (IsParseFailure(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// 代表的事件所屬的 <c>UID</c> 與它的所有事件（整個系列與個別的發生）；沒有符合的事件時 <c>UID</c> 為 <see langword="null"/>。
    /// </summary>
    internal static (string? Uid, List<CalendarEvent> Events) EventsOf(Calendar calendar)
    {
        CalendarEvent? first = calendar.Events.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Uid) && item.DtStart is not null);
        if (first is null)
        {
            return (null, []);
        }

        string uid = first.Uid!;
        return (uid, [.. calendar.Events.Where(item => item.Uid == uid && item.DtStart is not null)]);
    }

    /// <summary>
    /// Ical.Net 對格式錯誤的輸入可能擲出的例外。郵件內容不可信，這些都只代表「檔案無法解析」，不是程式的錯誤。
    /// </summary>
    internal static bool IsParseFailure(Exception exception) =>
        exception is SerializationException or FormatException or ArgumentException or InvalidOperationException or OverflowException
            or NotSupportedException or KeyNotFoundException or IndexOutOfRangeException or InvalidCastException or NullReferenceException
            or EvaluationException;

    /// <summary><c>mailto:</c> 網址中的位址（解碼、去掉前後空白）；值不是 <c>mailto:</c> 時是空字串。</summary>
    internal static string AddressOf(Uri? value)
    {
        string text = value?.OriginalString.Trim() ?? string.Empty;
        if (!text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string address = Uri.UnescapeDataString(text["mailto:".Length..]).Trim();
        return address.Contains('@', StringComparison.Ordinal) ? address : string.Empty;
    }

    /// <summary>檔案中有 <c>UID</c> 屬性（屬性名稱不分大小寫，在一行的開頭；摺行的續行以空白開頭，不會被誤認）。</summary>
    internal static bool HasUid(string text) => UidLine().IsMatch(text);

    /// <summary>
    /// 檔案中有 <c>DTSTAMP</c> 屬性。Ical.Net 為沒有它的事件填入現在的時間，那會讓沒有時間戳記的版本看起來最新，所以沒有時不採用。
    /// </summary>
    private static bool HasStamp(string text) => StampLine().IsMatch(text);

    [GeneratedRegex("^UID[;:]", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UidLine();

    [GeneratedRegex("^DTSTAMP[;:]", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StampLine();

    private static CalendarInvite? Read(Calendar calendar, TimeZoneInfo local, bool hasStamp)
    {
        (string? uid, List<CalendarEvent> events) = EventsOf(calendar);
        if (uid is null)
        {
            return null;
        }

        CalendarEvent main = events.FirstOrDefault(item => item.RecurrenceIdentifier is null) ?? events[0];
        InviteMethod method = MethodOf(calendar.Method);
        return new CalendarInvite
        {
            Method = method,
            Uid = uid,
            Sequence = Math.Max(0, main.Sequence),
            Stamp = hasStamp && main.DtStamp is { } stamp ? Resolve(stamp, calendar, TimeZoneInfo.Utc).Value.ToUniversalTime() : null,
            Summary = main.Summary?.Trim() ?? string.Empty,
            Time = TimeOf(main, calendar, local),
            Recurrence = RecurrenceOf(main, calendar, local),
            IsSingleOccurrence = main.RecurrenceIdentifier is not null,
            Location = main.Location?.Trim() ?? string.Empty,
            Organizer = main.Organizer is { } organizer ? new InvitePerson(NameOf(organizer.CommonName), AddressOf(organizer.Value)) : null,
            Attendees = [.. main.Attendees.Select(attendee => new InviteAttendee(
                new InvitePerson(NameOf(attendee.CommonName), AddressOf(attendee.Value)),
                ParticipationOf(attendee.ParticipationStatus)))],
            IsCancelled = method == InviteMethod.Cancel || string.Equals(main.Status?.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase),
        };
    }

    private static InviteMethod MethodOf(string? method) => method?.Trim().ToUpperInvariant() switch
    {
        "REQUEST" => InviteMethod.Request,
        "CANCEL" => InviteMethod.Cancel,
        "REPLY" => InviteMethod.Reply,
        _ => InviteMethod.Other,
    };

    private static InviteParticipation ParticipationOf(string? status) => status?.Trim().ToUpperInvariant() switch
    {
        "ACCEPTED" => InviteParticipation.Accepted,
        "TENTATIVE" => InviteParticipation.Tentative,
        "DECLINED" => InviteParticipation.Declined,
        "DELEGATED" => InviteParticipation.Delegated,
        _ => InviteParticipation.NeedsAction,
    };

    private static string? NameOf(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static InviteTime TimeOf(CalendarEvent main, Calendar calendar, TimeZoneInfo local)
    {
        CalDateTime start = main.DtStart!;
        CalDateTime? end = main.DtEnd ?? (main.Duration is { } duration ? start.Add(duration) : null);
        if (!start.HasTime)
        {
            // 全天：結束的日期不含；沒有結束或結束不晚於開始時是一天
            DateTimeOffset startDate = new(start.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            DateTimeOffset endDate = end is null ? startDate : new(end.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return new InviteTime(startDate, endDate > startDate ? endDate : startDate.AddDays(1), IsAllDay: true, TimeZone: null);
        }

        (DateTimeOffset startTime, string? zone) = Resolve(start, calendar, local);
        DateTimeOffset endTime = end is null ? startTime : Resolve(end, calendar, local).Value;
        return new InviteTime(startTime, endTime >= startTime ? endTime : startTime, IsAllDay: false, zone);
    }

    private static InviteRecurrence? RecurrenceOf(CalendarEvent main, Calendar calendar, TimeZoneInfo local)
    {
        if (main.RecurrenceRule is not { } rule)
        {
            return null;
        }

        InviteFrequency frequency = rule.Frequency switch
        {
            FrequencyType.Daily => InviteFrequency.Daily,
            FrequencyType.Weekly => InviteFrequency.Weekly,
            FrequencyType.Monthly => InviteFrequency.Monthly,
            FrequencyType.Yearly => InviteFrequency.Yearly,
            _ => InviteFrequency.Other,
        };

        // 每年重複而月份就是開始的月份時，BYMONTH 只是重述開始日期，不算另外的限制
        bool monthIsStart = frequency == InviteFrequency.Yearly && rule.ByMonth.Count == 1 && rule.ByMonth[0] == main.DtStart!.Month;
        bool otherParts = rule.BySecond.Count > 0
            || rule.ByMinute.Count > 0
            || rule.ByHour.Count > 0
            || rule.ByYearDay.Count > 0
            || rule.ByWeekNo.Count > 0
            || rule.BySetPosition.Count > 0
            || (rule.ByMonth.Count > 0 && !monthIsStart);
        return new InviteRecurrence(frequency, Math.Max(1, rule.Interval))
        {
            Weekdays = [.. rule.ByDay.Select(day => new InviteWeekday(day.DayOfWeek, day.Offset ?? 0))],
            MonthDays = [.. rule.ByMonthDay],
            Count = rule.Count,
            Until = rule.Until is { } until ? UntilDate(until, calendar, local) : null,
            HasOtherParts = otherParts,
        };
    }

    private static DateOnly UntilDate(CalDateTime until, Calendar calendar, TimeZoneInfo local)
    {
        if (!until.HasTime)
        {
            return until.Date;
        }

        DateTimeOffset instant = Resolve(until, calendar, local).Value;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, local).DateTime);
    }

    /// <summary>
    /// 有時刻的值換成確切的時刻：UTC 直接採用；有時區時依名稱或檔案中的 <c>VTIMEZONE</c> 換算，並帶回原時區的名稱；
    /// 浮動或時區無法辨識時當作本機時間。
    /// </summary>
    private static (DateTimeOffset Value, string? Zone) Resolve(CalDateTime value, Calendar calendar, TimeZoneInfo local)
    {
        DateTime wall = DateTime.SpecifyKind(value.Value, DateTimeKind.Unspecified);
        if (value.IsUtc)
        {
            return (new DateTimeOffset(wall, TimeSpan.Zero), null);
        }

        if (value.TzId is { Length: > 0 } tzid)
        {
            if (ZoneOf(tzid) is { } zone)
            {
                return (zone.AtLeniently(LocalDateTime.FromDateTime(wall)).ToDateTimeOffset(), tzid);
            }

            if (calendar.TimeZones.FirstOrDefault(item => string.Equals(item.TzId, tzid, StringComparison.Ordinal)) is { } defined
                && OffsetIn(defined, wall) is { } offset)
            {
                return (new DateTimeOffset(wall, offset), tzid);
            }
        }

        return (new DateTimeOffset(wall, local.GetUtcOffset(wall)), null);
    }

    /// <summary>以時區資料庫辨識的時區：IANA 名稱，或 Windows 名稱經 CLDR 的對照轉成的 IANA 時區。</summary>
    private static DateTimeZone? ZoneOf(string tzid)
    {
        IDateTimeZoneProvider tzdb = DateTimeZoneProviders.Tzdb;
        if (tzdb.GetZoneOrNull(tzid) is { } zone)
        {
            return zone;
        }

        return TzdbDateTimeZoneSource.Default.WindowsMapping.PrimaryMapping.TryGetValue(tzid, out string? iana) ? tzdb.GetZoneOrNull(iana) : null;
    }

    /// <summary>
    /// <c>VTIMEZONE</c> 在牆上時間 <paramref name="wall"/> 的位移：開始時刻（<c>DTSTART</c> 與每年的重複）不晚於它的觀測規則中最晚開始的那一個的
    /// <c>TZOFFSETTO</c>。沒有適用的規則時為 <see langword="null"/>。
    /// </summary>
    private static TimeSpan? OffsetIn(VTimeZone zone, DateTime wall)
    {
        DateTime? latest = null;
        TimeSpan? offset = null;
        foreach (VTimeZoneInfo observance in zone.TimeZoneInfos)
        {
            if (observance.OffsetTo is not { } to || LatestOnset(observance, wall) is not { } onset)
            {
                continue;
            }

            if (latest is null || onset > latest)
            {
                latest = onset;
                offset = to.Offset;
            }
        }

        return offset;
    }

    private static DateTime? LatestOnset(VTimeZoneInfo observance, DateTime wall)
    {
        if (observance.DtStart is not { } start || start.Value > wall)
        {
            return null;
        }

        DateTime latest = start.Value;

        // 只展開每年的規則（日光節約的規則都是每年），而且只看最近兩年內的幾次：不可信的檔案無法以頻繁的規則拖慢解析
        if (observance.RecurrenceRule is { Frequency: FrequencyType.Yearly })
        {
            DateTime from = wall.AddYears(-2) > latest ? wall.AddYears(-2) : latest;
            try
            {
                CalDateTime first = new(from.Year, from.Month, from.Day, from.Hour, from.Minute, from.Second, null);
                foreach (Occurrence occurrence in observance.GetOccurrences(first, null).Take(MaxOnsets))
                {
                    DateTime at = occurrence.Period.StartTime.Value;
                    if (at > wall)
                    {
                        break;
                    }

                    latest = at > latest ? at : latest;
                }
            }
            catch (Exception exception) when (IsParseFailure(exception))
            {
                // 重複規則無法展開：只以 DTSTART 判斷這個觀測規則
            }
        }

        return latest;
    }
}
