using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>時間值的寫法。</summary>
internal enum TimeFormKind
{
    /// <summary>全天的日期（<c>VALUE=DATE</c>）。</summary>
    Date,

    /// <summary>UTC（值帶 <c>Z</c>）。</summary>
    Utc,

    /// <summary>帶 <c>TZID</c> 的牆上時間（時區可能無法辨識，這時以浮動解讀）。</summary>
    Zoned,

    /// <summary>浮動的牆上時間。</summary>
    Floating,
}

/// <summary>
/// 一個時間值的寫法：全天、UTC、某個 <c>TZID</c> 的牆上時間或浮動，以及它代表的時區。
/// 系列的 <c>DTSTART</c> 的寫法決定 <c>EXDATE</c>、<c>RDATE</c>、<c>RECURRENCE-ID</c> 與 <c>UNTIL</c> 的寫法；
/// 「牆上時間」是這個寫法中的時間：全天是那一天的午夜，UTC 是 UTC 的時間，時區是那個時區的時間，浮動是它本身。
/// </summary>
internal sealed class TimeForm
{
    private TimeForm(TimeFormKind kind, string? zoneParameter, string? zoneName, DateTimeZone? zone)
    {
        Kind = kind;
        ZoneParameter = zoneParameter;
        ZoneName = zoneName;
        Zone = zone;
    }

    public static TimeForm Date { get; } = new(TimeFormKind.Date, null, null, null);

    public static TimeForm Utc { get; } = new(TimeFormKind.Utc, null, null, DateTimeZone.Utc);

    public static TimeForm Floating { get; } = new(TimeFormKind.Floating, null, null, null);

    public TimeFormKind Kind { get; }

    /// <summary><c>TZID</c> 參數在原文中的寫法（可能有引號）；不是帶時區的寫法時為 <see langword="null"/>。</summary>
    public string? ZoneParameter { get; }

    /// <summary><c>TZID</c> 的名稱（去掉引號）；不是帶時區的寫法時為 <see langword="null"/>。</summary>
    public string? ZoneName { get; }

    /// <summary>代表的時區：UTC、可以辨識的 <c>TZID</c>；全天、浮動與無法辨識的時區為 <see langword="null"/>。</summary>
    public DateTimeZone? Zone { get; }

    /// <summary>計時（不是全天）。</summary>
    public bool IsTimed => Kind != TimeFormKind.Date;

    /// <summary>
    /// 給編輯器的時區名稱：資料庫認得的是正式的名稱（UTC 是 <c>UTC</c>），檔內自訂或無法辨識的是原來的名稱，全天與沒有時區的浮動為 <see langword="null"/>。
    /// </summary>
    public string? DisplayZone => Kind switch
    {
        TimeFormKind.Utc => DateTimeZone.Utc.Id,
        TimeFormKind.Zoned => CanonicalZone(ZoneName!) ?? ZoneName,
        _ => null,
    };

    /// <summary>以時區的名稱建立帶時區的寫法；資料庫的名稱寫成正式的名稱，UTC 寫成 UTC。名稱不是資料庫的時區時為 <see langword="null"/>。</summary>
    public static TimeForm? ForDatabaseZone(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (TimeZoneNames.FromDatabase(name) is not { } zone)
        {
            return null;
        }

        if (zone == DateTimeZone.Utc)
        {
            return Utc;
        }

        string id = Canonical(zone.Id);
        return new TimeForm(TimeFormKind.Zoned, IcalLine.QuotedIfNeeded(id), id, zone);
    }

    /// <summary>以原文中的 <c>TZID</c> 建立帶時區的寫法（時區由檔案的時區層解析）。</summary>
    public static TimeForm ForParameter(string zoneParameter, CalendarTimeZoneResolver zones)
    {
        string name = IcalLine.ParameterValue("TZID=" + zoneParameter);
        return new TimeForm(TimeFormKind.Zoned, zoneParameter, name, zones.Resolve(name));
    }

    /// <summary>屬性行（<c>DTSTART</c> 等）的寫法。值無法讀取時為 <see langword="null"/>。</summary>
    public static TimeForm? Of(IcalLine line, CalendarTimeZoneResolver zones)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Value is not { } value || !IcalValues.TryParse(value, out _, out bool hasTime, out bool isUtc))
        {
            return null;
        }

        if (!hasTime)
        {
            return Date;
        }

        if (isUtc)
        {
            return Utc;
        }

        string? segment = line.Segments.Skip(1).FirstOrDefault(item => string.Equals(IcalLine.ParameterName(item), "TZID", StringComparison.OrdinalIgnoreCase));
        if (segment is null || IcalLine.ParameterValue(segment).Trim().Length == 0)
        {
            return Floating;
        }

        return ForParameter(segment[(segment.IndexOf('=', StringComparison.Ordinal) + 1)..], zones);
    }

    /// <summary>資料庫的時區的正式名稱（別名換成正式的，UTC 的各種寫法是 <c>UTC</c>）；不是資料庫的時區時為 <see langword="null"/>。</summary>
    public static string? CanonicalZone(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return TimeZoneNames.FromDatabase(name) is { } zone ? zone == DateTimeZone.Utc ? DateTimeZone.Utc.Id : Canonical(zone.Id) : null;
    }

    /// <summary>這個寫法中的牆上時間代表的時間；不存在的牆上時間往後移、重複的取較早的一次（與時區層相同）。</summary>
    public CalendarTime Time(DateTime wall) => Kind switch
    {
        TimeFormKind.Date => CalendarTime.OnDate(DateOnly.FromDateTime(wall)),
        _ when Zone is not null => CalendarTime.At(CalendarTimeZoneResolver.Moment(Zone.AtLeniently(LocalDateTime.FromDateTime(wall)))),
        _ => CalendarTime.FloatingAt(wall),
    };

    /// <summary>
    /// 一個時間在這個寫法中的牆上時間：時刻換到這個時區（無法辨識的時區取時刻自己的牆上時間）；
    /// 日期在計時的寫法中是那一天的 <paramref name="timeOfDay"/>；全天的寫法取日期。
    /// </summary>
    public DateTime Wall(CalendarTime time, TimeOnly timeOfDay)
    {
        DateTime wall = time.Kind switch
        {
            CalendarTimeKind.Instant => Zone is { } zone
                ? Instant.FromDateTimeOffset(time.Instant!.Value).InZone(zone).LocalDateTime.ToDateTimeUnspecified()
                : DateTime.SpecifyKind(time.Instant!.Value.DateTime, DateTimeKind.Unspecified),
            CalendarTimeKind.Floating => time.Floating!.Value,
            _ => time.Date!.Value.ToDateTime(IsTimed ? timeOfDay : TimeOnly.MinValue),
        };
        return Kind == TimeFormKind.Date ? wall.Date : wall;
    }

    /// <summary>以這個寫法寫出牆上時間：參數（<c>VALUE=DATE</c> 或 <c>TZID</c>）與值。</summary>
    public (IReadOnlyList<string> Parameters, string Value) Format(DateTime wall) => Kind switch
    {
        TimeFormKind.Date => (["VALUE=DATE"], IcalValues.Date(DateOnly.FromDateTime(wall))),
        TimeFormKind.Utc => ([], IcalValues.Utc(wall)),
        TimeFormKind.Zoned => (["TZID=" + ZoneParameter], IcalValues.Wall(wall)),
        _ => ([], IcalValues.Wall(wall)),
    };

    /// <summary>
    /// 規則的 <c>UNTIL</c>（包含）：全天是日期；代表確切時刻的寫法換成 UTC；浮動與無法辨識的時區是牆上時間。
    /// </summary>
    public string Until(DateTime wall) => Kind == TimeFormKind.Date
        ? IcalValues.Date(DateOnly.FromDateTime(wall))
        : Zone is { } zone
            ? IcalValues.Utc(zone.AtLeniently(LocalDateTime.FromDateTime(wall)).ToInstant().ToDateTimeUtc())
            : IcalValues.Wall(wall);

    /// <summary>兩種寫法相同：種類與時區的寫法一樣（時區名稱以原文的寫法比較）。</summary>
    public bool SameAs(TimeForm other) =>
        Kind == other.Kind && string.Equals(ZoneParameter, other.ZoneParameter, StringComparison.Ordinal);

    private static string Canonical(string id) =>
        TzdbDateTimeZoneSource.Default.CanonicalIdMap.TryGetValue(id, out string? canonical) ? canonical : id;
}
