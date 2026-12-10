using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Invites;

/// <summary>
/// 以 Ical.Net 解析郵件中的行事曆檔（iCalendar），取出卡片需要的事件資料。輸入是不可信的郵件內容：
/// 任何解析錯誤都傳回 <see langword="null"/>（不顯示卡片），不擲出例外；重複規則只做摘要、不展開，所以不會因規則而耗盡時間。
/// </summary>
/// <remarks>
/// 時區由 <see cref="CalendarTimeZoneResolver"/> 解析（資料庫認得的名稱優先，其次是檔案中同名的 <c>VTIMEZONE</c>）；
/// 無法辨識或沒有時區的時間當作本機時間（浮動）。
/// </remarks>
public static partial class CalendarInviteParser
{
    /// <summary>可以解析的最大字元數；邀請通常只有幾 KB，更大的內容不解析。</summary>
    public const int MaxLength = 1_000_000;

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
            // 多值的日期清單先拆成單值的行：Ical.Net 載入一行的值的時間是數量的平方
            if (IcalCalendar.Load(IcalText.SingleValuedDates(text)) is not { } calendar)
            {
                return null;
            }

            // 沒有 UID 的事件不能成為代表的事件：與行事曆資源的讀法相同，一個檔案有多個事件時卡片、回覆與行事曆中的事件才會取同一組
            IcalText.RemoveInventedEventUids(calendar, text);
            return Read(calendar, local, HasStamp(text));
        }
        catch (Exception exception) when (IsParseFailure(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// 代表的事件所屬的 <c>UID</c> 與它的所有事件（整個系列與個別的發生）；沒有符合的事件時 <c>UID</c> 為 <see langword="null"/>。
    /// </summary>
    internal static (string? Uid, List<CalendarEvent> Events) EventsOf(IcalCalendar calendar)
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

    private static CalendarInvite? Read(IcalCalendar calendar, TimeZoneInfo local, bool hasStamp)
    {
        (string? uid, List<CalendarEvent> events) = EventsOf(calendar);
        if (uid is null)
        {
            return null;
        }

        var zones = new CalendarTimeZoneResolver(calendar);
        CalendarEvent main = events.FirstOrDefault(item => item.RecurrenceIdentifier is null) ?? events[0];
        InviteMethod method = MethodOf(calendar.Method);
        return new CalendarInvite
        {
            Method = method,
            Uid = uid,
            Sequence = Math.Max(0, main.Sequence),
            Stamp = hasStamp && main.DtStamp is { } stamp ? Moment(zones.TimeOf(stamp), TimeZoneInfo.Utc).ToUniversalTime() : null,
            Summary = main.Summary?.Trim() ?? string.Empty,
            Time = TimeOf(main, zones, local),
            Recurrence = RecurrenceOf(main, zones, local),
            IsSingleOccurrence = main.RecurrenceIdentifier is not null,
            Location = main.Location?.Trim() ?? string.Empty,
            Organizer = main.Organizer is { } organizer ? new InvitePerson(NameOf(organizer.CommonName), AddressOf(organizer.Value)) : null,
            Attendees = [.. main.Attendees.Select(attendee => new InviteAttendee(
                new InvitePerson(NameOf(attendee.CommonName), AddressOf(attendee.Value)),
                ParticipationOf(attendee.ParticipationStatus)))],
            Comment = string.Join('\n', main.Comments.Select(comment => comment.Trim()).Where(comment => comment.Length > 0)),
            IsCancelled = method == InviteMethod.Cancel || string.Equals(main.Status?.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase),
        };
    }

    private static InviteMethod MethodOf(string? method) => method?.Trim().ToUpperInvariant() switch
    {
        "REQUEST" => InviteMethod.Request,
        "CANCEL" => InviteMethod.Cancel,
        "REPLY" => InviteMethod.Reply,
        "COUNTER" => InviteMethod.Counter,
        "DECLINECOUNTER" => InviteMethod.DeclineCounter,
        _ => InviteMethod.Other,
    };

    /// <summary>答覆狀態（<c>PARTSTAT</c>）；不認得的值是尚未答覆。</summary>
    internal static InviteParticipation ParticipationOf(string? status) => status?.Trim().ToUpperInvariant() switch
    {
        "ACCEPTED" => InviteParticipation.Accepted,
        "TENTATIVE" => InviteParticipation.Tentative,
        "DECLINED" => InviteParticipation.Declined,
        "DELEGATED" => InviteParticipation.Delegated,
        _ => InviteParticipation.NeedsAction,
    };

    /// <summary>名稱（<c>CN</c>）去掉前後空白；空白時為 <see langword="null"/>。</summary>
    internal static string? NameOf(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static InviteTime TimeOf(CalendarEvent main, CalendarTimeZoneResolver zones, TimeZoneInfo local)
    {
        CalDateTime start = main.DtStart!;
        CalendarTime from = zones.TimeOf(start);
        CalendarTime to = zones.EndOf(start, main.DtEnd, main.Duration);
        if (from.Date is { } startDate)
        {
            // 全天：結束的日期不含；沒有結束或結束不晚於開始時是一天
            return new InviteTime(DayOf(startDate), DayOf(to.Date!.Value), IsAllDay: true, TimeZone: null);
        }

        // 原時區只在時間有可以辨識的時區時才有；UTC 的值與浮動的時間沒有
        string? zone = from.Instant is not null && !start.IsUtc ? start.TzId : null;
        return new InviteTime(Moment(from, local), Moment(to, local), IsAllDay: false, zone);
    }

    private static DateTimeOffset DayOf(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>確切的時刻照原樣；浮動的牆上時間當作本機時間，位移是本機在那個時刻的位移。</summary>
    private static DateTimeOffset Moment(CalendarTime time, TimeZoneInfo local)
    {
        if (time.Instant is { } instant)
        {
            return instant;
        }

        DateTime wall = time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(wall, local.GetUtcOffset(wall));
    }

    private static InviteRecurrence? RecurrenceOf(CalendarEvent main, CalendarTimeZoneResolver zones, TimeZoneInfo local)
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
            Until = rule.Until is { } until ? UntilDate(until, zones, local) : null,
            HasOtherParts = otherParts,
        };
    }

    private static DateOnly UntilDate(CalDateTime until, CalendarTimeZoneResolver zones, TimeZoneInfo local)
    {
        if (!until.HasTime)
        {
            return until.Date;
        }

        DateTimeOffset instant = Moment(zones.TimeOf(until), local);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, local).DateTime);
    }
}
