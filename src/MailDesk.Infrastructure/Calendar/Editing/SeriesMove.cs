using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 以「所有的發生」移動系列：看到的那一次的開始改成新的開始，位移以牆上時間計算，系列的每個時間值都加上同樣的位移。
/// </summary>
/// <remarks>
/// 計時移到計時：位移是兩個牆上時間的差（每週一上午 9 點在日光節約時間前後都仍是 9 點），時區改變時以新時區寫出牆上時間相同的值。
/// 全天移到全天：位移是天數。全天與計時互換：日期加上天數的位移，計時的一邊取新開始的時刻（全天的一邊取日期）。
/// 「舊的牆上時間」以看到的時區解讀，所以系列已經被移動過之後仍以同一個位移計算移動之後的識別。
/// </remarks>
internal sealed class SeriesMove
{
    private readonly bool _fromDate;
    private readonly bool _toDate;
    private readonly DateTimeZone? _fromZone;
    private readonly DateTimeZone? _toZone;
    private readonly TimeSpan _wallDelta;
    private readonly int _dayDelta;
    private readonly TimeOnly _toTime;

    private SeriesMove(bool fromDate, bool toDate, DateTimeZone? fromZone, DateTimeZone? toZone, TimeSpan wallDelta, int dayDelta, TimeOnly toTime)
    {
        _fromDate = fromDate;
        _toDate = toDate;
        _fromZone = fromZone;
        _toZone = toZone;
        _wallDelta = wallDelta;
        _dayDelta = dayDelta;
        _toTime = toTime;
    }

    /// <summary>移動前後的時間的種類與時區相同，位移是零。</summary>
    public bool IsIdentity => _fromDate == _toDate && _wallDelta == TimeSpan.Zero && _dayDelta == 0 && string.Equals(_fromZone?.Id, _toZone?.Id, StringComparison.Ordinal);

    /// <summary>以看到的開始與改成的開始建立；<paramref name="resolve"/> 解析欄位的時區名稱。</summary>
    public static SeriesMove Between(CalendarEventFields seen, CalendarEventFields changed, Func<string?, DateTimeZone?> resolve)
    {
        DateTimeZone? fromZone = ZoneOf(seen, resolve);
        DateTimeZone? toZone = ZoneOf(changed, resolve);
        DateTime from = WallIn(seen.Start, fromZone, TimeOnly.MinValue);
        DateTime to = WallIn(changed.Start, toZone, TimeOnly.MinValue);
        int days = DateOnly.FromDateTime(to).DayNumber - DateOnly.FromDateTime(from).DayNumber;
        return new SeriesMove(seen.IsAllDay, changed.IsAllDay, fromZone, toZone, to - from, days, TimeOnly.FromDateTime(to));
    }

    /// <summary>欄位的時區：全天與浮動為 <see langword="null"/>；確切時刻的時區無法解析時以它當時的位移當作固定的時區。</summary>
    public static DateTimeZone? ZoneOf(CalendarEventFields fields, Func<string?, DateTimeZone?> resolve)
    {
        if (fields.Start.Kind != CalendarTimeKind.Instant)
        {
            return null;
        }

        return resolve(fields.TimeZone) ?? DateTimeZone.ForOffset(Offset.FromTimeSpan(fields.Start.Instant!.Value.Offset));
    }

    /// <summary>移動前的一個值在移動前的牆上時間：時刻換到看到的時區，日期在計時的系列中是那一天的 <paramref name="timeOfDay"/>。</summary>
    public DateTime FromWall(CalendarTime time, TimeOnly timeOfDay) => _fromDate
        ? DayOf(time, _fromZone).ToDateTime(TimeOnly.MinValue)
        : WallIn(time, _fromZone, timeOfDay);

    /// <summary>移動前的牆上時間在移動之後的牆上時間（全天的一邊是午夜）。</summary>
    public DateTime MapWall(DateTime wall) => (_fromDate, _toDate) switch
    {
        (true, true) => wall.Date.AddDays(_dayDelta),
        (true, false) => wall.Date.AddDays(_dayDelta) + _toTime.ToTimeSpan(),
        (false, true) => wall.Date.AddDays(_dayDelta),
        _ => wall + _wallDelta,
    };

    /// <summary>移動之後的時間：全天是日期、移動之後有時區時是那個時區中的時刻，否則是浮動的牆上時間。</summary>
    public CalendarTime ToTime(DateTime wall) => _toDate
        ? CalendarTime.OnDate(DateOnly.FromDateTime(wall))
        : _toZone is { } zone
            ? CalendarTime.At(CalendarTimeZoneResolver.Moment(zone.AtLeniently(LocalDateTime.FromDateTime(wall))))
            : CalendarTime.FloatingAt(wall);

    /// <summary>一個值移動之後的時間。</summary>
    public CalendarTime Map(CalendarTime time, TimeOnly timeOfDay) => ToTime(MapWall(FromWall(time, timeOfDay)));

    /// <summary>移動前在 <paramref name="wall"/> 的發生移動之後日期改變的天數。</summary>
    public int DateShift(DateTime wall) => DateOnly.FromDateTime(MapWall(wall)).DayNumber - DateOnly.FromDateTime(wall).DayNumber;

    /// <summary>移動之後的時刻是否改變了一天中的時間（計時移到計時時）。</summary>
    public bool ChangesTimeOfDay => !_fromDate && !_toDate && _wallDelta.Ticks % TimeSpan.TicksPerDay != 0;

    private static DateTime WallIn(CalendarTime time, DateTimeZone? zone, TimeOnly timeOfDay) => time.Kind switch
    {
        CalendarTimeKind.Instant => zone is null
            ? DateTime.SpecifyKind(time.Instant!.Value.DateTime, DateTimeKind.Unspecified)
            : Instant.FromDateTimeOffset(time.Instant!.Value).InZone(zone).LocalDateTime.ToDateTimeUnspecified(),
        CalendarTimeKind.Floating => time.Floating!.Value,
        _ => time.Date!.Value.ToDateTime(timeOfDay),
    };

    private static DateOnly DayOf(CalendarTime time, DateTimeZone? zone) => time.Date ?? DateOnly.FromDateTime(WallIn(time, zone, TimeOnly.MinValue));
}
