using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;
using IcalDuration = Ical.Net.DataTypes.Duration;

namespace MailDesk.Infrastructure.Calendar.TimeZones;

/// <summary>
/// 一份行事曆檔中 <c>TZID</c> 的解析，以及把檔案中的時間換成 <see cref="CalendarTime"/>。
/// </summary>
/// <remarks>
/// 解析順序：UTC 的各種寫法 → IANA 名稱 → Windows 名稱（以 CLDR 的對照轉為 IANA）→ 檔內同名的 <c>VTIMEZONE</c>
/// （Outlook 的顯示名稱與「Customized Time Zone」由此處理）→ 都不成立時當作浮動。檔內的 <c>VTIMEZONE</c> 可能過時
/// （例如已經廢除日光節約時間的地區），所以資料庫認得的名稱一律以資料庫為準。
/// 不存在的牆上時間（日光節約時間開始時跳過的一小時）往後移到存在的時間，重複的牆上時間取較早的那一次。
/// 每個執行個體快取自己檔案的結果，不是執行緒安全的。
/// </remarks>
public sealed class CalendarTimeZoneResolver
{
    private readonly IcalCalendar _calendar;
    private readonly Dictionary<string, DateTimeZone?> _resolved = new(StringComparer.Ordinal);

    /// <summary>以一份已載入的行事曆檔建立；檔內的 <c>VTIMEZONE</c> 在需要時才轉換。</summary>
    public CalendarTimeZoneResolver(IcalCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        _calendar = calendar;
    }

    /// <summary>
    /// <c>TZID</c> 代表的時區：資料庫的時區（識別碼是 IANA 名稱或 <c>UTC</c>）、檔內 <c>VTIMEZONE</c> 建立的時區（識別碼是合成的，
    /// 或固定位移時是「UTC+08」的形式）；沒有名稱或無法辨識時為 <see langword="null"/>（浮動）。
    /// </summary>
    public DateTimeZone? Resolve(string? tzid)
    {
        if (string.IsNullOrWhiteSpace(tzid))
        {
            return null;
        }

        if (!_resolved.TryGetValue(tzid, out DateTimeZone? zone))
        {
            zone = TimeZoneNames.FromDatabase(tzid) ?? Defined(tzid);
            _resolved[tzid] = zone;
        }

        return zone;
    }

    /// <summary>
    /// 檔案中的一個時間：沒有時刻的是全天的日期；值帶 <c>Z</c>（或 <c>TZID</c> 是 UTC）的是 UTC 的時刻，忽略 <c>TZID</c>；
    /// 時區可以解析的是確切的時刻，位移是那個時區在那個時刻的位移；其他是浮動的牆上時間。
    /// </summary>
    public CalendarTime TimeOf(CalDateTime value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.HasTime)
        {
            return CalendarTime.OnDate(value.Date);
        }

        DateTime wall = DateTime.SpecifyKind(value.Value, DateTimeKind.Unspecified);
        if (value.IsUtc)
        {
            return CalendarTime.At(new DateTimeOffset(wall, TimeSpan.Zero));
        }

        return Resolve(value.TzId) is { } zone ? CalendarTime.At(Moment(zone.AtLeniently(LocalDateTime.FromDateTime(wall)))) : CalendarTime.FloatingAt(wall);
    }

    /// <summary>
    /// 事件的結束：有 <paramref name="end"/>（<c>DTEND</c>）時採用它；否則以 <paramref name="duration"/>（<c>DURATION</c>）計算，
    /// 天與週是名目上的長度（在開始的時區中加到牆上時間，跨日光節約時間的一天仍是同一個牆上時間），時、分、秒是確切的長度；
    /// 兩者都沒有時計時的事件等於開始、全天的事件是開始的隔天。全天的結束日不含。結束早於開始（或種類不同）時以開始為準，
    /// 全天的事件至少一天。
    /// </summary>
    public CalendarTime EndOf(CalDateTime start, CalDateTime? end, IcalDuration? duration)
    {
        ArgumentNullException.ThrowIfNull(start);
        CalendarTime from = TimeOf(start);
        if (from.Date is { } startDate)
        {
            DateOnly? endDate = end is not null ? end.Date : duration is { } length ? startDate.AddDays(NominalDays(length)) : null;
            return CalendarTime.OnDate(endDate is { } date && date > startDate ? date : startDate.AddDays(1));
        }

        CalendarTime to = end is not null ? TimeOf(end) : duration is { } span ? Add(start, from, span) : from;
        bool later = (from.Instant, to.Instant, from.Floating, to.Floating) switch
        {
            ({ } a, { } b, _, _) => b >= a,
            (_, _, { } a, { } b) => b >= a,
            _ => false,
        };
        return later ? to : from;
    }

    /// <summary>
    /// NodaTime 的時刻轉成 <see cref="DateTimeOffset"/>：時刻不變；位移只能是整數分鐘而且在正負 14 小時之內，
    /// 秒數捨去，超出範圍（只有很久以前的地方時）時以 UTC 表示。
    /// </summary>
    internal static DateTimeOffset Moment(ZonedDateTime value)
    {
        DateTimeOffset utc = value.ToInstant().ToDateTimeOffset();
        long minutes = value.Offset.Seconds / 60;
        return Math.Abs(minutes) <= 14 * 60 ? utc.ToOffset(TimeSpan.FromMinutes(minutes)) : utc;
    }

    // 長度的各部分已經帶有正負號
    private static int NominalDays(IcalDuration duration) => ((duration.Weeks ?? 0) * 7) + (duration.Days ?? 0);

    private CalendarTime Add(CalDateTime start, CalendarTime from, IcalDuration duration)
    {
        var exact = NodaTime.Duration.FromSeconds(((duration.Hours ?? 0) * 3600L) + ((duration.Minutes ?? 0) * 60L) + (duration.Seconds ?? 0));
        int days = NominalDays(duration);
        if (from.Floating is { } wall)
        {
            return CalendarTime.FloatingAt(wall.AddDays(days) + exact.ToTimeSpan());
        }

        DateTimeZone zone = start.IsUtc ? DateTimeZone.Utc : Resolve(start.TzId) ?? DateTimeZone.Utc;
        LocalDateTime local = LocalDateTime.FromDateTime(start.Value).PlusDays(days);
        Instant instant = zone.AtLeniently(local).ToInstant() + exact;
        return CalendarTime.At(Moment(instant.InZone(zone)));
    }

    private DateTimeZone? Defined(string tzid)
    {
        string name = TimeZoneNames.Normalize(tzid);
        VTimeZone? component = _calendar.TimeZones.FirstOrDefault(item => item.TzId is { } id && string.Equals(TimeZoneNames.Normalize(id), name, StringComparison.Ordinal));
        return component is null ? null : DefinedTimeZone.From(component);
    }
}
