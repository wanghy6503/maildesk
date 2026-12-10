using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Editing;

namespace MailDesk.Presentation.Calendar;

/// <summary>拖曳事件的哪個部分：本體（移動）、上緣（調整開始）或下緣（調整結束）。</summary>
public enum CalendarDragKind
{
    Move,
    ResizeStart,
    ResizeEnd,
}

/// <summary>檢視中的一個區域：日與週的時間格、日與週上方的全天列，或月檢視的格子。</summary>
public enum CalendarDropArea
{
    TimeGrid,
    AllDayRow,
    MonthCell,
}

/// <summary>檢視中的一個位置：區域、那一天，以及時間格中的時刻（從午夜起算的分鐘，0 到 1440；全天列與月的格子不用）。</summary>
/// <param name="Area">區域。</param>
/// <param name="Date">那一天（本機）。</param>
/// <param name="Minute">時間格中的時刻。</param>
public readonly record struct CalendarDropPoint(CalendarDropArea Area, DateOnly Date, double Minute = 0);

/// <summary>以鍵盤移動或調整事件。</summary>
public enum CalendarKeyMove
{
    /// <summary>提早 15 分鐘。</summary>
    Earlier,

    /// <summary>延後 15 分鐘。</summary>
    Later,

    /// <summary>移到前一天。</summary>
    PreviousDay,

    /// <summary>移到後一天。</summary>
    NextDay,

    /// <summary>結束提早 15 分鐘（全天的事件是一天）。</summary>
    EndEarlier,

    /// <summary>結束延後 15 分鐘（全天的事件是一天）。</summary>
    EndLater,
}

/// <summary>
/// 移動或調整之後的開始與結束，以本機的觀點表示：全天是日期（結束不含），計時是確切的時刻，浮動的事件是牆上時間。
/// 寫回之前以 <see cref="CalendarMoves.Apply"/> 換成事件原本的時區。
/// </summary>
/// <param name="Start">開始。</param>
/// <param name="End">結束。</param>
public readonly record struct CalendarMoveTimes(CalendarTime Start, CalendarTime End)
{
    /// <summary>全天的事件。</summary>
    public bool IsAllDay => Start.Kind == CalendarTimeKind.Date;
}

/// <summary>
/// 拖曳與鍵盤的移動、調整與框選的時間計算。位置一律是本機時區的牆上時間（不存在的時間往後移到存在的時間，重複的時間取較早的一次，
/// 由 <see cref="ICalendarTimeZones.ToInstant"/> 決定）；計時事件移動時保持經過的時間長度，所以跨過日光節約時間的日子長度也不變。
/// 天數的位移以牆上時間加減，不以確切的時刻加減 24 小時。
/// </summary>
public static class CalendarMoves
{
    /// <summary>拖曳對齊的分鐘數。</summary>
    public const int SnapMinutes = 15;

    /// <summary>按住 Alt 拖曳時對齊的分鐘數（不對齊）。</summary>
    public const int FineSnapMinutes = 1;

    /// <summary>鍵盤每次移動或調整的分鐘數。</summary>
    public const int KeyStepMinutes = 15;

    /// <summary>全天事件拖到時間格時的長度。</summary>
    public static readonly TimeSpan TimedFromAllDay = TimeSpan.FromHours(1);

    private const double DayMinutes = 24 * 60;

    /// <summary>
    /// 拖曳放下（或拖曳中預覽）的結果。<paramref name="grab"/> 是按下的位置，<paramref name="drop"/> 是目前的位置；
    /// 兩者的區域決定是移動、在時間格與全天列之間互換，或以天移動。不能放在那裡（例如把上下緣拖到全天列）時為 <see langword="null"/>。
    /// </summary>
    /// <param name="occurrence">拖曳的那一次發生。</param>
    /// <param name="kind">拖曳的部分。</param>
    /// <param name="grab">按下的位置。</param>
    /// <param name="drop">目前的位置。</param>
    /// <param name="fine">按住 Alt：以 1 分鐘對齊。</param>
    /// <param name="zones">時區的換算；本機時區是 <see cref="ICalendarTimeZones.LocalZoneId"/>。</param>
    public static CalendarMoveTimes? ForDrag(CalendarOccurrence occurrence, CalendarDragKind kind, CalendarDropPoint grab, CalendarDropPoint drop, bool fine, ICalendarTimeZones zones)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(zones);
        int unit = fine ? FineSnapMinutes : SnapMinutes;
        LocalTimes source = LocalTimes.Of(occurrence, zones);
        if (kind != CalendarDragKind.Move)
        {
            // 上下緣只在時間格中，而且只有計時的事件有
            if (drop.Area != CalendarDropArea.TimeGrid || source.AllDay)
            {
                return null;
            }

            DateTime edge = Snap(WallAt(drop), unit);
            return kind == CalendarDragKind.ResizeStart ? source.WithStart(edge, unit, zones) : source.WithEnd(edge, unit, zones);
        }

        int days = drop.Date.DayNumber - grab.Date.DayNumber;
        switch (drop.Area)
        {
            case CalendarDropArea.TimeGrid when grab.Area == CalendarDropArea.TimeGrid:
                // 在時間格中移動：開始加上指標移動的距離，再對齊
                return source.MoveTo(Snap(source.Start.AddMinutes((days * DayMinutes) + drop.Minute - grab.Minute), unit), zones);
            case CalendarDropArea.TimeGrid:
                // 從全天列拖到時間格：全天的事件變成計時（1 小時），跨日的計時事件保持長度，開始是放下的位置
                DateTime start = Snap(WallAt(drop), unit);
                return source.AllDay ? Timed(start, TimedFromAllDay, zones) : source.MoveTo(start, zones);
            case CalendarDropArea.AllDayRow when grab.Area == CalendarDropArea.TimeGrid:
                // 從時間格拖到全天列：變成那一天的全天事件
                return new CalendarMoveTimes(CalendarTime.OnDate(drop.Date), CalendarTime.OnDate(drop.Date.AddDays(1)));
            default:
                // 全天列與月檢視：以天對齊，全天與計時都不變
                return source.ShiftDays(days, zones);
        }
    }

    /// <summary>
    /// 按在時間格中事件的一段的上緣或下緣時拖曳的部分：跨午夜的事件每天一段，只有含開始的那一段（事件的第一天）的上緣調整開始、
    /// 只有含結束的那一段（事件的最後一天）的下緣調整結束；其他段的上下緣是那一天的午夜，與本體一樣是移動。
    /// </summary>
    /// <param name="item">事件。</param>
    /// <param name="day">按下的那一段是哪一天。</param>
    /// <param name="topEdge">按在這一段的上緣。</param>
    /// <param name="bottomEdge">按在這一段的下緣。</param>
    public static CalendarDragKind EdgeKind(CalendarEventItemViewModel item, DateOnly day, bool topEdge, bool bottomEdge)
    {
        ArgumentNullException.ThrowIfNull(item);
        return topEdge && day == item.FirstDay ? CalendarDragKind.ResizeStart
            : bottomEdge && day == item.LastDay ? CalendarDragKind.ResizeEnd
            : CalendarDragKind.Move;
    }

    /// <summary>
    /// 鍵盤的移動與調整：上下 15 分鐘、左右一天、調整結束 15 分鐘（全天的事件以天調整）。
    /// 全天的事件不能以 15 分鐘移動、結束不能早於或等於開始，這些情形為 <see langword="null"/>。
    /// </summary>
    public static CalendarMoveTimes? ForKey(CalendarOccurrence occurrence, CalendarKeyMove move, ICalendarTimeZones zones)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(zones);
        LocalTimes source = LocalTimes.Of(occurrence, zones);
        return move switch
        {
            CalendarKeyMove.Earlier or CalendarKeyMove.Later when source.AllDay => null,
            CalendarKeyMove.Earlier => source.Nudge(-KeyStepMinutes),
            CalendarKeyMove.Later => source.Nudge(KeyStepMinutes),
            CalendarKeyMove.PreviousDay => source.ShiftDays(-1, zones),
            CalendarKeyMove.NextDay => source.ShiftDays(1, zones),
            CalendarKeyMove.EndEarlier => source.ResizeEnd(-1),
            CalendarKeyMove.EndLater => source.ResizeEnd(1),
            _ => throw new ArgumentOutOfRangeException(nameof(move), move, "Unknown keyboard move."),
        };
    }

    /// <summary>
    /// 在空白的時間格框選（或按兩下）的範圍：時間格是兩個位置之間（開始往前、結束往後對齊到 15 分鐘，至少 15 分鐘）；
    /// 全天列與月的格子是兩天之間的全天事件（包含兩端）。兩個位置的區域不同時以 <paramref name="from"/> 的區域為準。
    /// </summary>
    public static CalendarMoveTimes ForSelection(CalendarDropPoint from, CalendarDropPoint to, ICalendarTimeZones zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        if (from.Area != CalendarDropArea.TimeGrid || to.Area != CalendarDropArea.TimeGrid)
        {
            DateOnly first = from.Date < to.Date ? from.Date : to.Date;
            DateOnly last = from.Date < to.Date ? to.Date : from.Date;
            return new CalendarMoveTimes(CalendarTime.OnDate(first), CalendarTime.OnDate(last.AddDays(1)));
        }

        DateTime a = WallAt(from);
        DateTime b = WallAt(to);
        DateTime start = Floor(a < b ? a : b, SnapMinutes);
        DateTime end = Ceiling(a < b ? b : a, SnapMinutes);
        if (end <= start)
        {
            end = start.AddMinutes(SnapMinutes);
        }

        return new CalendarMoveTimes(CalendarTime.At(zones.ToInstant(start, zones.LocalZoneId)), CalendarTime.At(zones.ToInstant(end, zones.LocalZoneId)));
    }

    /// <summary>
    /// 移動或調整的結果換成要寫回的欄位：只改開始、結束與時區，其他欄位就是看到的值。計時的事件保留原本的時區
    /// （以那個時區在新時刻的位移表示，時區無法辨識時沿用原文的位移）；全天變成計時的事件使用本機時區；變成全天時沒有時區。
    /// </summary>
    /// <remarks>
    /// 全天與計時互換時與編輯器切換全天相同：顯示為改成預設（全天是空閒、計時是忙碌），變成計時時去掉開始之後的提醒
    /// （只有全天的事件可以有，例如當天上午 9 點；提醒不能編輯時不動）。
    /// </remarks>
    public static CalendarEventFields Apply(CalendarEventFields seen, CalendarMoveTimes times, ICalendarTimeZones zones, bool alarmsEditable = true)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(zones);
        CalendarEventFields kind = seen.IsAllDay == times.IsAllDay ? seen
            : times.IsAllDay ? seen with { Transparency = CalendarTransparency.Free }
            : seen with
            {
                Transparency = CalendarTransparency.Busy,
                Alarms = alarmsEditable ? [.. seen.Alarms.Where(alarm => alarm.Offset <= TimeSpan.Zero)] : seen.Alarms,
            };
        if (times.Start.Instant is not { } start || times.End.Instant is not { } end)
        {
            // 全天的日期，或浮動的牆上時間（浮動的事件沒有時區）
            return kind with { Start = times.Start, End = times.End, TimeZone = times.IsAllDay ? null : seen.TimeZone };
        }

        string? zone = seen.IsAllDay ? zones.LocalZoneId : seen.TimeZone;
        TimeSpan? original = seen.Start.Instant?.Offset;
        return kind with
        {
            Start = CalendarTime.At(InZone(start, zone, original, zones)),
            End = CalendarTime.At(InZone(end, zone, seen.End.Instant?.Offset ?? original, zones)),
            TimeZone = zone,
        };
    }

    /// <summary>開始的日期在事件的時區中改變了（重複事件的範圍的詢問用：規則不能整體移到其他日期時只能修改這一次）。</summary>
    public static bool DateChanged(CalendarEventFields seen, CalendarEventFields changed, ICalendarTimeZones zones)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(zones);
        return !CalendarEventFieldsComparison.SameTime(seen.Start, changed.Start)
            && DateIn(seen.Start, seen.TimeZone, zones) != DateIn(changed.Start, changed.TimeZone, zones);
    }

    /// <summary>兩組時間相同（確切的時刻、日期或牆上時間都相同）。</summary>
    public static bool SameTimes(CalendarEventFields seen, CalendarEventFields changed)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(changed);
        return CalendarEventFieldsComparison.SameTime(seen.Start, changed.Start)
            && CalendarEventFieldsComparison.SameTime(seen.End, changed.End)
            && string.Equals(seen.TimeZone, changed.TimeZone, StringComparison.Ordinal);
    }

    /// <summary>時間在本機的牆上時間（全天是那一天的午夜），供預覽的位置與提示。</summary>
    public static (DateTime Start, DateTime End) LocalWall(CalendarMoveTimes times, ICalendarTimeZones zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        return (Wall(times.Start, zones), Wall(times.End, zones));
    }

    /// <summary>拖曳中與框選中的時間提示：全天是日期（或日期的範圍），計時是日期加上開始與結束的時刻（跨日時各自帶日期）。</summary>
    public static string Describe(CalendarMoveTimes times, ICalendarTimeZones zones, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(culture);
        (DateTime start, DateTime end) = LocalWall(times, zones);
        if (times.IsAllDay)
        {
            DateTime last = end.AddDays(-1);
            return last.Date <= start.Date
                ? CalendarStrings.Format("Drag.AllDay", start.ToString("M", culture))
                : CalendarStrings.Format("Drag.AllDayRange", start.ToString("M", culture), last.ToString("M", culture));
        }

        return start.Date == end.Date || (end.TimeOfDay == TimeSpan.Zero && end.Date == start.Date.AddDays(1))
            ? CalendarStrings.Format("Drag.Timed", start.ToString("M", culture), start.ToString("t", culture), end.ToString("t", culture))
            : CalendarStrings.Format("Drag.TimedRange", start.ToString("M", culture) + " " + start.ToString("t", culture), end.ToString("M", culture) + " " + end.ToString("t", culture));
    }

    /// <summary>對齊到最近的 <paramref name="unit"/> 分鐘。</summary>
    public static DateTime Snap(DateTime wall, int unit) =>
        wall.Date.AddMinutes(Math.Round(wall.TimeOfDay.TotalMinutes / unit, MidpointRounding.AwayFromZero) * unit);

    private static DateTime Floor(DateTime wall, int unit) => wall.Date.AddMinutes(Math.Floor(wall.TimeOfDay.TotalMinutes / unit) * unit);

    private static DateTime Ceiling(DateTime wall, int unit) => wall.Date.AddMinutes(Math.Ceiling(wall.TimeOfDay.TotalMinutes / unit) * unit);

    private static DateTime WallAt(CalendarDropPoint point) => point.Date.ToDateTime(TimeOnly.MinValue).AddMinutes(Math.Clamp(point.Minute, 0, DayMinutes));

    private static CalendarMoveTimes Timed(DateTime start, TimeSpan length, ICalendarTimeZones zones)
    {
        DateTimeOffset instant = zones.ToInstant(start, zones.LocalZoneId);
        return new CalendarMoveTimes(CalendarTime.At(instant), CalendarTime.At(instant + length));
    }

    private static DateTime Wall(CalendarTime time, ICalendarTimeZones zones) => time switch
    {
        { Instant: { } instant } => zones.ToWall(instant, zones.LocalZoneId),
        { Date: { } date } => date.ToDateTime(TimeOnly.MinValue),
        { Floating: { } wall } => wall,
        _ => default,
    };

    /// <summary>確切的時刻以時區在那個時刻的位移表示；時區無法辨識時沿用原文的位移，都沒有時以本機時區的位移。</summary>
    private static DateTimeOffset InZone(DateTimeOffset instant, string? zone, TimeSpan? original, ICalendarTimeZones zones)
    {
        if (zone is not null && zones.Find(zone, instant) is { } info)
        {
            return instant.ToOffset(info.Offset);
        }

        if (original is { } offset)
        {
            return instant.ToOffset(offset);
        }

        return instant.ToOffset(zones.Find(zones.LocalZoneId, instant)?.Offset ?? instant.Offset);
    }

    private static DateOnly? DateIn(CalendarTime time, string? zone, ICalendarTimeZones zones) =>
        time.Instant is { } instant && zone is not null && zones.Find(zone, instant) is not null
            ? DateOnly.FromDateTime(zones.ToWall(instant, zone))
            : CalendarRecurrenceRules.DateOf(time);

    /// <summary>一次發生在本機的開始與結束：全天是日期的午夜，浮動是牆上時間，計時是確切的時刻換成的本機牆上時間。</summary>
    private readonly record struct LocalTimes(DateTime Start, DateTime End, bool AllDay, bool Floating, DateTimeOffset StartsAt, DateTimeOffset EndsAt)
    {
        public static LocalTimes Of(CalendarOccurrence occurrence, ICalendarTimeZones zones) => occurrence.Start switch
        {
            { Date: { } date } => new(
                date.ToDateTime(TimeOnly.MinValue),
                (occurrence.End.Date ?? date.AddDays(1)).ToDateTime(TimeOnly.MinValue),
                AllDay: true,
                Floating: false,
                occurrence.StartsAt,
                occurrence.EndsAt),
            { Floating: { } wall } => new(wall, occurrence.End.Floating ?? wall, AllDay: false, Floating: true, occurrence.StartsAt, occurrence.EndsAt),
            _ => new(
                zones.ToWall(occurrence.StartsAt, zones.LocalZoneId),
                zones.ToWall(occurrence.EndsAt, zones.LocalZoneId),
                AllDay: false,
                Floating: false,
                occurrence.StartsAt,
                occurrence.EndsAt),
        };

        /// <summary>開始移到本機的牆上時間 <paramref name="start"/>，保持經過的時間長度（浮動的事件保持牆上時間的長度）。</summary>
        public CalendarMoveTimes MoveTo(DateTime start, ICalendarTimeZones zones)
        {
            if (Floating)
            {
                return new(CalendarTime.FloatingAt(start), CalendarTime.FloatingAt(start + (End - Start)));
            }

            DateTimeOffset instant = zones.ToInstant(start, zones.LocalZoneId);
            return new(CalendarTime.At(instant), CalendarTime.At(instant + (EndsAt - StartsAt)));
        }

        /// <summary>
        /// 鍵盤的 15 分鐘：計時的事件以確切的時刻加減（在日光節約時間結束時重複的一小時中，牆上時間加減會跳到另一次而往反方向移動），
        /// 浮動的事件以牆上時間加減。
        /// </summary>
        public CalendarMoveTimes Nudge(int minutes) => Floating
            ? new(CalendarTime.FloatingAt(Start.AddMinutes(minutes)), CalendarTime.FloatingAt(End.AddMinutes(minutes)))
            : new(CalendarTime.At(StartsAt.AddMinutes(minutes)), CalendarTime.At(EndsAt.AddMinutes(minutes)));

        /// <summary>以天移動：全天的日期加減，計時的牆上時間加減（同一個時刻），長度不變。</summary>
        public CalendarMoveTimes ShiftDays(int days, ICalendarTimeZones zones) => AllDay
            ? new(CalendarTime.OnDate(DateOnly.FromDateTime(Start).AddDays(days)), CalendarTime.OnDate(DateOnly.FromDateTime(End).AddDays(days)))
            : MoveTo(Start.AddDays(days), zones);

        /// <summary>開始改成 <paramref name="start"/>，結束不變；至少留下 <paramref name="unit"/> 分鐘。</summary>
        public CalendarMoveTimes WithStart(DateTime start, int unit, ICalendarTimeZones zones)
        {
            if (Floating)
            {
                DateTime latest = End.AddMinutes(-unit);
                return new(CalendarTime.FloatingAt(start > latest ? latest : start), CalendarTime.FloatingAt(End));
            }

            DateTimeOffset instant = zones.ToInstant(start, zones.LocalZoneId);
            DateTimeOffset limit = EndsAt.AddMinutes(-unit);
            return new(CalendarTime.At(instant > limit ? limit : instant), CalendarTime.At(EndsAt));
        }

        /// <summary>結束改成 <paramref name="end"/>，開始不變；至少留下 <paramref name="unit"/> 分鐘。</summary>
        public CalendarMoveTimes WithEnd(DateTime end, int unit, ICalendarTimeZones zones)
        {
            if (Floating)
            {
                DateTime earliest = Start.AddMinutes(unit);
                return new(CalendarTime.FloatingAt(Start), CalendarTime.FloatingAt(end < earliest ? earliest : end));
            }

            DateTimeOffset instant = zones.ToInstant(end, zones.LocalZoneId);
            DateTimeOffset limit = StartsAt.AddMinutes(unit);
            return new(CalendarTime.At(StartsAt), CalendarTime.At(instant < limit ? limit : instant));
        }

        /// <summary>鍵盤調整結束：計時 15 分鐘（確切的時刻）、全天一天；結束不能早於或等於開始。</summary>
        public CalendarMoveTimes? ResizeEnd(int direction)
        {
            if (AllDay)
            {
                DateOnly first = DateOnly.FromDateTime(Start);
                DateOnly end = DateOnly.FromDateTime(End).AddDays(direction);
                return end <= first ? null : new(CalendarTime.OnDate(first), CalendarTime.OnDate(end));
            }

            if (Floating)
            {
                DateTime wall = End.AddMinutes(direction * KeyStepMinutes);
                return wall <= Start ? null : new(CalendarTime.FloatingAt(Start), CalendarTime.FloatingAt(wall));
            }

            DateTimeOffset instant = EndsAt.AddMinutes(direction * KeyStepMinutes);
            return instant <= StartsAt ? null : new(CalendarTime.At(StartsAt), CalendarTime.At(instant));
        }
    }
}
