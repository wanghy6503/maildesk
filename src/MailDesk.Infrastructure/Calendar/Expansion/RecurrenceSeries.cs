using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;
using IcalPeriod = Ical.Net.DataTypes.Period;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>展開中的一次發生：時間、識別與取得欄位的事件元件。</summary>
internal sealed record SeriesOccurrence(
    CalendarEventComponent Component,
    CalendarTime? RecurrenceId,
    CalendarTime Start,
    CalendarTime End,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    bool IsRecurring,
    bool IsException);

/// <summary>一個系列在一個視窗中的展開：發生（不依序）、完整程度，以及系列是否有限而且在上限內走完。</summary>
internal sealed record SeriesExpansion(List<SeriesOccurrence> Occurrences, CalendarExpansion Expansion, bool Finite);

/// <summary>
/// 一個 <c>UID</c> 的系列：開始、規則、<c>RDATE</c>、<c>EXDATE</c> 與例外，在一個時間視窗中展開成每一次發生。
/// </summary>
/// <remarks>
/// <para>
/// 系列的每一次（以下稱「位置」）以系列的牆上時間表示：計時的系列是開始的時區中的牆上時間，浮動的是牆上時間本身，全天的是日期的午夜。
/// 位置換成確切的時刻時，計時的系列依它的時區、浮動與全天的依呼叫端傳入的本機時區；不存在的牆上時間往後移、重複的取較早的一次。
/// 開始的時間一律是第一次發生（iCalendar 的定義，<c>COUNT</c> 也把它算在內），<c>RRULE</c> 的日期由 <see cref="RuleEvaluation"/> 產生，<c>RDATE</c> 加入、<c>EXDATE</c> 去掉
/// （以位置比對；計時的系列中只有日期的 <c>EXDATE</c> 去掉那一天的所有位置）。
/// </para>
/// <para>
/// 例外以 <c>RECURRENCE-ID</c> 對應位置（換成系列的牆上時間比對；計時的系列中只寫日期的例外對應那一天的第一個位置）。
/// 同一個位置有多個例外時取序號最大的，序號相同取檔案中較後面的。只針對一次的例外以它自己的時間與內容取代那一次；
/// 帶 <c>RANGE=THISANDFUTURE</c> 的例外取代自己那一次，之後的位置套用它的時間位移（在系列的牆上時間上）、長度與內容。
/// 多個 <c>THISANDFUTURE</c> 依序套用：每一個相對於當時（前一個套用之後）的狀態改變時間與內容，所以一個位置取它之前最近的那一個。
/// 只針對一次的例外不受 <c>THISANDFUTURE</c> 影響（它是另一個元件），<c>EXDATE</c> 優先於例外。
/// 例外對應的位置不在系列中時（規則改過之後留下的舊例外）不出現；從視窗外移進來的例外以規則確認它的位置。
/// 沒有系列元件、只有例外時，每個例外是獨立的一次發生。
/// </para>
/// </remarks>
internal sealed class RecurrenceSeries
{
    /// <summary>一個系列在一個視窗中最多的發生數。</summary>
    public const int MaxOccurrencesPerWindow = 2_000;

    /// <summary>視窗換成牆上時間之後前後多取的範圍：涵蓋時區的位移與日光節約時間的差異。</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromDays(2);

    private static readonly Instant Lowest = Instant.FromUtc(2, 1, 2, 0, 0);

    private static readonly Instant Highest = Instant.FromUtc(9998, 12, 30, 0, 0);

    private readonly CalendarEventComponent? _master;
    private readonly SeriesKind _kind;
    private readonly DateTimeZone _zone;
    private readonly DateTimeZone _endZone;
    private readonly DateTime _start;
    private readonly SlotLength _length;
    private readonly List<RuleEvaluation> _rules = [];
    private readonly SortedDictionary<DateTime, SlotLength?> _dates = [];
    private readonly HashSet<DateTime> _excluded = [];
    private readonly HashSet<DateOnly> _excludedDays = [];
    private readonly Dictionary<DateTime, CalendarEventComponent> _replacements = [];
    private readonly Dictionary<DateOnly, CalendarEventComponent> _dayReplacements = [];
    private readonly List<FutureRange> _ranges = [];
    private readonly List<CalendarEventComponent> _orphans = [];
    private bool _truncated;

    private RecurrenceSeries(string uid, CalendarEventComponent? master, SeriesKind kind, DateTimeZone zone, DateTimeZone endZone, DateTime start, SlotLength length)
    {
        Uid = uid;
        _master = master;
        _kind = kind;
        _zone = zone;
        _endZone = endZone;
        _start = start;
        _length = length;
    }

    /// <summary>系列的牆上時間的種類。</summary>
    private enum SeriesKind
    {
        Instant,
        Floating,
        Date,
    }

    public string Uid { get; }

    /// <summary>有系列元件，而且它有重複的規則或 <c>RDATE</c>。</summary>
    public bool IsRecurringSeries => _master is not null && IsRecurring;

    /// <summary>有規則沒有結束，或它的 <c>COUNT</c>、<c>UNTIL</c> 在增量的上限內走不完。</summary>
    public bool IsEndless => _rules.Any(rule => !rule.CanFinish);

    /// <summary>系列有重複的規則或 <c>RDATE</c>。</summary>
    private bool IsRecurring => _rules.Count > 0 || _dates.Count > 0;

    private bool IsTimed => _kind != SeriesKind.Date;

    /// <summary>
    /// 由解析的一組元件建立系列。<paramref name="recurrence"/> 是同一個系列元件在第二份原文中的事件（規則與日期清單，<c>TZID</c> 照原樣），
    /// 以 <paramref name="zones"/> 解讀；沒有系列元件時為 <see langword="null"/>。<paramref name="local"/> 用來解讀浮動與全天的系列寫成 UTC 的期限。
    /// </summary>
    public static RecurrenceSeries Create(
        string uid,
        CalendarEventComponent? master,
        CalendarEvent? recurrence,
        IEnumerable<CalendarEventComponent> exceptions,
        CalendarTimeZoneResolver zones,
        DateTimeZone local)
    {
        if (master is null)
        {
            var orphans = new RecurrenceSeries(uid, null, SeriesKind.Date, local, local, default, default);
            orphans._orphans.AddRange(Latest(exceptions, component => component.RecurrenceId!.Value));
            return orphans;
        }

        CalDateTime? start = recurrence?.DtStart;
        RecurrenceSeries series;
        switch (master.Start.Kind)
        {
            case CalendarTimeKind.Date:
                series = new RecurrenceSeries(uid, master, SeriesKind.Date, local, local, master.Start.Date!.Value.ToDateTime(TimeOnly.MinValue), SlotLength.OfDays(DaysBetween(master.Start, master.End)));
                break;
            case CalendarTimeKind.Floating:
                series = new RecurrenceSeries(uid, master, SeriesKind.Floating, local, local, master.Start.Floating!.Value, SlotLength.Exact(master.End.Floating is { } end ? Positive(end - master.Start.Floating!.Value) : TimeSpan.Zero));
                break;
            default:
                DateTimeZone zone = master.TimeZone is { } tzid ? zones.Resolve(tzid) ?? DateTimeZone.Utc : DateTimeZone.Utc;
                DateTimeZone endZone = recurrence?.DtEnd is { HasTime: true } dtEnd ? dtEnd.IsUtc ? DateTimeZone.Utc : zones.Resolve(dtEnd.TzId) ?? zone : zone;

                // 規則從寫在原文中的牆上時間展開（不存在的時間也照原樣，之後每一次再依時區解讀）
                DateTime wall = start is { HasTime: true } ? start.Value : WallIn(Instant.FromDateTimeOffset(master.Start.Instant!.Value), zone);
                series = new RecurrenceSeries(uid, master, SeriesKind.Instant, zone, endZone, wall, LengthOf(master, recurrence));
                break;
        }

        if (recurrence is not null)
        {
            series.ReadRecurrence(recurrence, zones, local);
        }

        series.ReadExceptions(exceptions);
        return series;
    }

    /// <summary>
    /// 視窗中的發生（與視窗重疊：開始早於視窗的結束，結束晚於視窗的開始；長度為零的在視窗中）。
    /// <paramref name="all"/> 時展開整個系列（用於系列跨度：不限發生數，視窗不限）。
    /// </summary>
    public SeriesExpansion Expand(CalendarWindow window, DateTimeZone local, ExpansionBudget budget, bool all, CancellationToken cancellationToken)
    {
        List<SeriesOccurrence> occurrences = [];
        if (_master is null)
        {
            foreach (CalendarEventComponent orphan in _orphans)
            {
                SeriesOccurrence occurrence = FromComponent(orphan, orphan.RecurrenceId, local, isRecurring: true);
                if (all || Overlaps(occurrence, window))
                {
                    occurrences.Add(occurrence);
                }
            }

            return new SeriesExpansion(occurrences, CalendarExpansion.Complete, Finite: true);
        }

        var state = new ExpansionState(window, local, budget, all, cancellationToken);
        if (!all && _rules.Any(rule => rule.IsTooFrequent))
        {
            // 以秒或分鐘重複：只有第一次發生（開始的時間）
            if (Occurrence(Resolved(_start), null, state) is { } first && Overlaps(first, window))
            {
                occurrences.Add(first);
            }

            return new SeriesExpansion(occurrences, CalendarExpansion.FirstOnly, Finite: false);
        }

        DateTime from = all ? RuleEvaluation.MinWall : Subtract(WallOf(Instant.FromDateTimeOffset(window.Start), local), Slack);
        DateTime to = all ? RuleEvaluation.MaxWall : Add(WallOf(Instant.FromDateTimeOffset(window.End), local), Slack);
        DateTime counted = all ? RuleEvaluation.MinWall : Add(from, Slack - TimeSpan.FromDays(1));
        foreach ((DateTime low, DateTime high, TimeSpan shift) in Ranges(from, to))
        {
            List<(DateTime Wall, SlotLength? Length)> slots = Slots(low, high, Subtract(counted, shift), state);
            if (all)
            {
                AddLatest(slots, occurrences, state);
                continue;
            }

            foreach ((DateTime wall, SlotLength? length) in slots)
            {
                state.Processed.Add(wall);
                if (Occurrence(wall, length, state) is { } occurrence && Overlaps(occurrence, window))
                {
                    occurrences.Add(occurrence);
                }
            }
        }

        if (!all)
        {
            AddMovedIn(occurrences, state);
        }

        if (occurrences.Count > MaxOccurrencesPerWindow && !all)
        {
            occurrences.Sort((a, b) => a.StartsAt.CompareTo(b.StartsAt));
            occurrences.RemoveRange(MaxOccurrencesPerWindow, occurrences.Count - MaxOccurrencesPerWindow);
            state.Limited = true;
        }

        bool limited = state.Limited || _truncated;
        return new SeriesExpansion(occurrences, limited ? CalendarExpansion.Partial : CalendarExpansion.Complete, Finite: !limited && _rules.All(state.Exhausted.Contains));
    }

    /// <summary>系列中所有可能的開始：系列的開始、每個 <c>RDATE</c> 與每個例外的開始（例外可以移到開始之前），不展開規則；用於系列跨度。</summary>
    public IEnumerable<CalendarTime> PossibleStarts() =>
        _master is null
            ? _orphans.Select(component => component.Start)
            : [_master.Start, .. _replacements.Values.Select(component => component.Start), .. _dayReplacements.Values.Select(component => component.Start), .. _dates.Keys.Select(SlotTime)];

    private static bool Overlaps(SeriesOccurrence occurrence, CalendarWindow window) =>
        occurrence.StartsAt < window.End
        && (occurrence.EndsAt > window.Start || (occurrence.EndsAt == occurrence.StartsAt && occurrence.StartsAt >= window.Start));

    private static DateTime Clamp(DateTime wall) => wall < RuleEvaluation.MinWall ? RuleEvaluation.MinWall : wall > RuleEvaluation.MaxWall ? RuleEvaluation.MaxWall : wall;

    /// <summary>牆上時間加上一段時間，限制在可以處理的範圍內（很長的事件或很大的位移不會溢位）。</summary>
    private static DateTime Add(DateTime wall, TimeSpan span) => Subtract(wall, -span);

    private static TimeSpan Positive(TimeSpan span) => span < TimeSpan.Zero ? TimeSpan.Zero : span;

    private static int DaysBetween(CalendarTime start, CalendarTime end) =>
        start.Date is { } from && end.Date is { } to && to.DayNumber > from.DayNumber ? to.DayNumber - from.DayNumber : 1;

    /// <summary>計時的系列每一次的長度：有 <c>DTEND</c> 時是確切的長度；以 <c>DURATION</c> 的天與週寫成的是名目上的長度（在牆上時間加天數）。</summary>
    private static SlotLength LengthOf(CalendarEventComponent master, CalendarEvent? recurrence)
    {
        TimeSpan exact = Positive(master.End.Instant is { } end ? end - master.Start.Instant!.Value : TimeSpan.Zero);
        if (recurrence is { DtEnd: null, Duration: { } duration })
        {
            // 長度的各部分已經帶有正負號
            int days = ((duration.Weeks ?? 0) * 7) + (duration.Days ?? 0);
            TimeSpan time = new TimeSpan(duration.Hours ?? 0, duration.Minutes ?? 0, duration.Seconds ?? 0);
            if (days > 0 && time >= TimeSpan.Zero)
            {
                return SlotLength.Nominal(days, time);
            }
        }

        return SlotLength.Exact(exact);
    }

    /// <summary>每個 <c>RECURRENCE-ID</c>（或其他鍵）保留序號最大的一個元件，序號相同取較後面的。</summary>
    private static IEnumerable<CalendarEventComponent> Latest<TKey>(IEnumerable<CalendarEventComponent> components, Func<CalendarEventComponent, TKey> key)
        where TKey : notnull =>
        components
            .Select((component, index) => (component, index))
            .GroupBy(item => key(item.component))
            .Select(group => group.OrderBy(item => item.component.Sequence).ThenBy(item => item.index).Last().component);

    /// <summary>
    /// 確切的時刻在時區中的牆上時間；用於視窗：計時的系列換到它的時區，浮動與全天的換到本機時區。可以處理的範圍之外的時刻取範圍的兩端。
    /// </summary>
    private DateTime WallOf(Instant instant, DateTimeZone local) => WallIn(instant, _kind == SeriesKind.Instant ? _zone : local);

    /// <summary>確切的時刻在時區中的牆上時間；可以處理的範圍之外（年份接近 1 或 9999）的時刻取範圍的兩端，不會溢位。</summary>
    private static DateTime WallIn(Instant instant, DateTimeZone zone) =>
        instant <= Lowest ? RuleEvaluation.MinWall
        : instant >= Highest ? RuleEvaluation.MaxWall
        : instant.InZone(zone).LocalDateTime.ToDateTimeUnspecified();

    /// <summary>檔案中的時間換成系列的牆上時間（例外的識別、<c>RDATE</c>、<c>EXDATE</c>），以 <see cref="Resolved"/> 的形式。</summary>
    private DateTime ToWall(CalendarTime time) => _kind switch
    {
        SeriesKind.Date => (time.Date ?? DateOnly.FromDateTime(time.Floating ?? time.Instant!.Value.DateTime)).ToDateTime(TimeOnly.MinValue),
        SeriesKind.Floating => time.Floating ?? time.Instant?.DateTime ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue),
        _ => time.Instant is { } instant
            ? WallIn(Instant.FromDateTimeOffset(instant), _zone)
            : Resolved(time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue)),
    };

    /// <summary>
    /// 計時的系列的位置以它在時區中實際的牆上時間為鍵：日光節約時間開始時跳過的時間往後移，與移到的那個位置是同一次
    /// （同一個時刻只出現一次）。規則仍以原文的牆上時間展開，之後的日子不受影響。浮動與全天的位置照原樣。
    /// </summary>
    private DateTime Resolved(DateTime wall) =>
        _kind == SeriesKind.Instant && wall > RuleEvaluation.MinWall && wall < RuleEvaluation.MaxWall
            ? _zone.AtLeniently(LocalDateTime.FromDateTime(wall)).LocalDateTime.ToDateTimeUnspecified()
            : wall;

    private void ReadRecurrence(CalendarEvent recurrence, CalendarTimeZoneResolver zones, DateTimeZone local)
    {
        _truncated = recurrence.Properties.ContainsKey(RecurrenceText.TruncatedMarker);
        foreach (RecurrenceRule rule in recurrence.Properties.AllOf("RRULE").Select(property => property.Value).OfType<RecurrenceRule>())
        {
            DateTime? until = rule.Until is { } value ? UntilWall(value, local) : null;
            if (RuleEvaluation.Create(rule, _start, IsTimed, until) is { } evaluation)
            {
                _rules.Add(evaluation);
            }
            else
            {
                _truncated = true;
            }
        }

        foreach (IcalPeriod period in Periods(recurrence, "RDATE"))
        {
            CalendarTime time = zones.TimeOf(period.StartTime);
            DateTime wall = time.Date is { } date && IsTimed ? Resolved(date.ToDateTime(TimeOnly.FromDateTime(_start))) : ToWall(time);
            SlotLength? length = period.EndTime is { } end ? LengthBetween(time, zones.TimeOf(end))
                : period.Duration is { } duration ? SlotLength.Exact(Positive(duration.ToTimeSpanUnspecified())) : null;
            if (!_dates.TryGetValue(wall, out SlotLength? existing) || existing is null)
            {
                _dates[wall] = length;
            }
        }

        foreach (IcalPeriod period in Periods(recurrence, "EXDATE"))
        {
            CalendarTime time = zones.TimeOf(period.StartTime);
            if (time.Date is { } day && IsTimed)
            {
                _excludedDays.Add(day);
            }
            else
            {
                _excluded.Add(ToWall(time));
            }
        }
    }

    /// <summary>規則的期限換成系列的牆上時間（含）：只有日期的期限包含那一整天；UTC 的期限換到系列的時區（浮動與全天的換到本機時區）。</summary>
    private DateTime UntilWall(CalDateTime until, DateTimeZone local)
    {
        if (!until.HasTime)
        {
            return IsTimed ? until.Date.ToDateTime(new TimeOnly(23, 59, 59)) : until.Date.ToDateTime(TimeOnly.MinValue);
        }

        if (until.IsUtc)
        {
            Instant instant = Instant.FromDateTimeUtc(DateTime.SpecifyKind(until.Value, DateTimeKind.Utc));
            return WallIn(instant, _kind == SeriesKind.Instant ? _zone : local);
        }

        return until.Value;
    }

    private SlotLength LengthBetween(CalendarTime start, CalendarTime end) => (start, end) switch
    {
        ({ Instant: { } a }, { Instant: { } b }) => SlotLength.Exact(Positive(b - a)),
        ({ Floating: { } a }, { Floating: { } b }) => SlotLength.Exact(Positive(b - a)),
        ({ Date: { } a }, { Date: { } b }) => SlotLength.OfDays(Math.Max(1, b.DayNumber - a.DayNumber)),
        _ => _length,
    };

    private static IEnumerable<IcalPeriod> Periods(CalendarEvent component, string name) =>
        component.Properties.AllOf(name).SelectMany(property => property.Values.OfType<IEnumerable<IcalPeriod>>()).SelectMany(list => list);

    private void ReadExceptions(IEnumerable<CalendarEventComponent> exceptions)
    {
        // 只寫日期的識別在計時的系列中以那一天比對，其他以牆上時間比對
        List<CalendarEventComponent> all = [.. exceptions];
        foreach (CalendarEventComponent component in Latest(all.Where(item => !IsDayKey(item)), item => ToWall(item.RecurrenceId!.Value)))
        {
            DateTime wall = ToWall(component.RecurrenceId!.Value);
            _replacements[wall] = component;
            if (component.IsThisAndFuture && component.Start.Kind == _master!.Start.Kind)
            {
                _ranges.Add(new FutureRange(wall, ToWall(component.Start) - wall, component, LengthBetween(component.Start, component.End)));
            }
        }

        foreach (CalendarEventComponent component in Latest(all.Where(IsDayKey), item => item.RecurrenceId!.Value.Date!.Value))
        {
            _dayReplacements[component.RecurrenceId!.Value.Date!.Value] = component;
        }

        _ranges.Sort((a, b) => a.Wall.CompareTo(b.Wall));

        bool IsDayKey(CalendarEventComponent component) => IsTimed && component.RecurrenceId!.Value.Kind == CalendarTimeKind.Date;
    }

    /// <summary>
    /// 要產生位置的範圍：沒有 <c>THISANDFUTURE</c> 的部分是視窗往前延伸一次的長度；每個 <c>THISANDFUTURE</c> 之後的位置會位移，
    /// 範圍往反方向移動同樣的量，並限制在它與下一個之間。
    /// </summary>
    private IEnumerable<(DateTime Low, DateTime High, TimeSpan Shift)> Ranges(DateTime from, DateTime to)
    {
        TimeSpan longest = _dates.Values.Select(length => length?.Approximate ?? TimeSpan.Zero).Append(_length.Approximate).Max();
        DateTime limit = _ranges.Count > 0 ? _ranges[0].Wall : RuleEvaluation.MaxWall;
        yield return (Clamp(Subtract(from, longest)), Min(to, limit), TimeSpan.Zero);
        for (int index = 0; index < _ranges.Count; index++)
        {
            FutureRange range = _ranges[index];
            DateTime next = index + 1 < _ranges.Count ? _ranges[index + 1].Wall : RuleEvaluation.MaxWall;
            DateTime low = Clamp(Subtract(Subtract(from, range.Shift), range.Length.Approximate));
            DateTime high = Clamp(Subtract(to, range.Shift));
            low = low > range.Wall ? low : range.Wall;
            high = high < next ? high : next;
            if (low < high)
            {
                yield return (low, high, range.Shift);
            }
        }
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Subtract(DateTime wall, TimeSpan span)
    {
        long ticks = wall.Ticks - span.Ticks;
        return ticks < RuleEvaluation.MinWall.Ticks ? RuleEvaluation.MinWall : ticks > RuleEvaluation.MaxWall.Ticks ? RuleEvaluation.MaxWall : new DateTime(ticks);
    }

    /// <summary>
    /// 整個系列（系列跨度）只需要最晚的結束：同一段中一般的位置長度與位移都相同，結束隨位置遞增，所以只取最後一個沒有被去掉、
    /// 也沒有被取代的位置；另外加上帶有自己長度的 <c>RDATE</c> 與取代位置的例外（它們的結束可能更晚）。
    /// </summary>
    private void AddLatest(List<(DateTime Wall, SlotLength? Length)> slots, List<SeriesOccurrence> occurrences, ExpansionState state)
    {
        for (int index = slots.Count - 1; index >= 0; index--)
        {
            if (!IsExcluded(slots[index].Wall) && !_replacements.ContainsKey(slots[index].Wall))
            {
                occurrences.Add(Occurrence(slots[index].Wall, slots[index].Length, state)!);
                break;
            }
        }

        foreach ((DateTime wall, SlotLength? length) in slots)
        {
            if ((length is not null || _replacements.ContainsKey(wall) || (IsTimed && _dayReplacements.ContainsKey(DateOnly.FromDateTime(wall))))
                && Occurrence(wall, length, state) is { } occurrence)
            {
                occurrences.Add(occurrence);
            }
        }
    }

    /// <summary>範圍中的位置（開始、<c>RDATE</c> 與規則產生的），遞增、不重複；同一個位置有 <c>RDATE</c> 帶的長度時保留它。</summary>
    private List<(DateTime Wall, SlotLength? Length)> Slots(DateTime low, DateTime high, DateTime counted, ExpansionState state)
    {
        List<(DateTime Wall, SlotLength? Length)> slots = [];
        if (_start >= low && _start < high)
        {
            slots.Add((Resolved(_start), null));
        }

        foreach ((DateTime wall, SlotLength? length) in _dates)
        {
            if (wall >= high)
            {
                break;
            }

            if (wall >= low)
            {
                slots.Add((wall, length));
            }
        }

        int most = state.All ? int.MaxValue : MaxOccurrencesPerWindow + _excluded.Count + _replacements.Count + 1;
        foreach (RuleEvaluation rule in _rules)
        {
            RuleSlots result = rule.Evaluate(low, high, most, counted, state.Budget, state.CancellationToken);
            state.Limited |= result.Stop == RuleStop.Limited;
            if (result.Stop == RuleStop.Exhausted)
            {
                state.Exhausted.Add(rule);
            }

            foreach (DateTime wall in result.Walls)
            {
                slots.Add((Resolved(wall), null));
            }
        }

        slots.Sort((a, b) => a.Wall != b.Wall ? a.Wall.CompareTo(b.Wall) : (a.Length is null).CompareTo(b.Length is null));
        int kept = 0;
        for (int index = 0; index < slots.Count; index++)
        {
            if (kept == 0 || slots[index].Wall != slots[kept - 1].Wall)
            {
                slots[kept++] = slots[index];
            }
        }

        slots.RemoveRange(kept, slots.Count - kept);
        return slots;
    }

    private bool IsExcluded(DateTime wall) => _excluded.Contains(wall) || (IsTimed && _excludedDays.Contains(DateOnly.FromDateTime(wall)));

    /// <summary>一個位置的發生；被 <c>EXDATE</c> 去掉時為 <see langword="null"/>。</summary>
    private SeriesOccurrence? Occurrence(DateTime wall, SlotLength? length, ExpansionState state)
    {
        if (IsExcluded(wall))
        {
            return null;
        }

        CalendarTime? recurrenceId = IsRecurring ? SlotTime(wall) : null;
        if (_replacements.TryGetValue(wall, out CalendarEventComponent? replacement))
        {
            return FromComponent(replacement, SlotTime(wall), state.Local, IsRecurring);
        }

        if (IsTimed && _dayReplacements.TryGetValue(DateOnly.FromDateTime(wall), out CalendarEventComponent? day) && state.Days.Add(DateOnly.FromDateTime(wall)))
        {
            return FromComponent(day, SlotTime(wall), state.Local, IsRecurring);
        }

        // 在它之前最近的 THISANDFUTURE（它自己那一次已經由上面取代）
        int index = _ranges.FindLastIndex(range => range.Wall < wall);
        return index >= 0
            ? FromSlot(Add(wall, _ranges[index].Shift), _ranges[index].Length, _ranges[index].Component, recurrenceId, state.Local, isException: true, _zone)
            : FromSlot(wall, length ?? _length, _master!, recurrenceId, state.Local, isException: false, _endZone);
    }

    /// <summary>
    /// 例外移進視窗、而它的位置不在產生的範圍中（移動的距離很遠）：以規則確認位置在系列中之後才出現。
    /// </summary>
    private void AddMovedIn(List<SeriesOccurrence> occurrences, ExpansionState state)
    {
        foreach ((DateTime wall, CalendarEventComponent component) in _replacements)
        {
            if (state.Processed.Contains(wall) || IsExcluded(wall))
            {
                continue;
            }

            SeriesOccurrence occurrence = FromComponent(component, SlotTime(wall), state.Local, IsRecurring);
            if (Overlaps(occurrence, state.Window) && IsMember(wall, state))
            {
                occurrences.Add(occurrence);
            }
        }

        foreach ((DateOnly day, CalendarEventComponent component) in _dayReplacements)
        {
            if (state.Days.Contains(day) || state.Processed.Any(wall => DateOnly.FromDateTime(wall) == day))
            {
                continue;
            }

            SeriesOccurrence occurrence = FromComponent(component, null, state.Local, IsRecurring);
            if (Overlaps(occurrence, state.Window) && FirstOn(day, state) is { } wall && !IsExcluded(wall))
            {
                occurrences.Add(occurrence with { RecurrenceId = SlotTime(wall) });
            }
        }
    }

    private bool IsMember(DateTime wall, ExpansionState state)
    {
        if (wall == Resolved(_start) || _dates.ContainsKey(wall))
        {
            return true;
        }

        // 跳過的時間在原文中寫在移到的時間之前（至多一天），一併評估
        DateTime from = Subtract(wall, TimeSpan.FromDays(1));
        foreach (RuleEvaluation rule in _rules)
        {
            RuleSlots result = rule.Evaluate(from, wall.AddTicks(1), int.MaxValue, from, state.Budget, state.CancellationToken);
            if (result.Walls.Any(slot => Resolved(slot) == wall))
            {
                return true;
            }

            state.Limited |= result.Stop == RuleStop.Limited;
        }

        return false;
    }

    private DateTime? FirstOn(DateOnly day, ExpansionState state)
    {
        DateTime low = day.ToDateTime(TimeOnly.MinValue);
        List<(DateTime Wall, SlotLength? Length)> slots = Slots(low, low.AddDays(1), low, state);
        return slots.Count > 0 ? slots[0].Wall : null;
    }

    /// <summary>位置以 <c>RECURRENCE-ID</c> 的形式表示：計時的系列是那個時區中的確切時刻，浮動的是牆上時間，全天的是日期。</summary>
    private CalendarTime SlotTime(DateTime wall) => _kind switch
    {
        SeriesKind.Date => CalendarTime.OnDate(DateOnly.FromDateTime(wall)),
        SeriesKind.Floating => CalendarTime.FloatingAt(wall),
        _ => CalendarTime.At(CalendarTimeZoneResolver.Moment(_zone.AtLeniently(LocalDateTime.FromDateTime(wall)))),
    };

    /// <summary>由位置的牆上時間與長度組成一次發生。</summary>
    private SeriesOccurrence FromSlot(DateTime wall, SlotLength length, CalendarEventComponent component, CalendarTime? recurrenceId, DateTimeZone local, bool isException, DateTimeZone endZone)
    {
        switch (_kind)
        {
            case SeriesKind.Date:
                {
                    var date = LocalDate.FromDateTime(wall);
                    var end = LocalDate.FromDateTime(Add(wall, TimeSpan.FromDays(Math.Max(1, length.Days))));
                    return new SeriesOccurrence(
                        component,
                        recurrenceId,
                        CalendarTime.OnDate(date.ToDateOnly()),
                        CalendarTime.OnDate(end.ToDateOnly()),
                        CalendarTimeZoneResolver.Moment(local.AtStartOfDay(date)),
                        CalendarTimeZoneResolver.Moment(local.AtStartOfDay(end)),
                        IsRecurring,
                        isException);
                }

            case SeriesKind.Floating:
                {
                    DateTime end = Add(wall, length.Approximate);
                    return new SeriesOccurrence(
                        component,
                        recurrenceId,
                        CalendarTime.FloatingAt(wall),
                        CalendarTime.FloatingAt(end),
                        CalendarTimeZoneResolver.Moment(local.AtLeniently(LocalDateTime.FromDateTime(wall))),
                        CalendarTimeZoneResolver.Moment(local.AtLeniently(LocalDateTime.FromDateTime(end))),
                        IsRecurring,
                        isException);
                }

            default:
                {
                    Instant start = _zone.AtLeniently(LocalDateTime.FromDateTime(wall)).ToInstant();
                    Instant end = length.IsNominal
                        ? _zone.AtLeniently(LocalDateTime.FromDateTime(Add(wall, TimeSpan.FromDays(length.Days)))).ToInstant() + NodaTime.Duration.FromTimeSpan(length.Time)
                        : start + NodaTime.Duration.FromTimeSpan(length.Time);
                    end = end < start ? start : end > Highest ? Highest : end;
                    return new SeriesOccurrence(
                        component,
                        recurrenceId,
                        CalendarTime.At(CalendarTimeZoneResolver.Moment(start.InZone(_zone))),
                        CalendarTime.At(CalendarTimeZoneResolver.Moment(end.InZone(endZone))),
                        CalendarTimeZoneResolver.Moment(start.InZone(local)),
                        CalendarTimeZoneResolver.Moment(end.InZone(local)),
                        IsRecurring,
                        isException);
                }
        }
    }

    /// <summary>以元件自己的時間組成一次發生（例外）。</summary>
    private static SeriesOccurrence FromComponent(CalendarEventComponent component, CalendarTime? recurrenceId, DateTimeZone local, bool isRecurring) =>
        new(component, recurrenceId, component.Start, component.End, InstantOf(component.Start, local), InstantOf(component.End, local), isRecurring, IsException: true);

    /// <summary>時間的確切時刻，以 <paramref name="local"/> 的位移表示：全天的是那一天的本機午夜，浮動的以本機時區解讀。</summary>
    private static DateTimeOffset InstantOf(CalendarTime time, DateTimeZone local) => time.Kind switch
    {
        CalendarTimeKind.Date => CalendarTimeZoneResolver.Moment(local.AtStartOfDay(LocalDate.FromDateOnly(time.Date!.Value))),
        CalendarTimeKind.Floating => CalendarTimeZoneResolver.Moment(local.AtLeniently(LocalDateTime.FromDateTime(time.Floating!.Value))),
        _ => CalendarTimeZoneResolver.Moment(Instant.FromDateTimeOffset(time.Instant!.Value).InZone(local)),
    };

    /// <summary>一次發生的長度。計時的系列：確切的長度（<see cref="Time"/>），或名目上的天數加上確切的時間；全天的：天數。</summary>
    private readonly record struct SlotLength(int Days, TimeSpan Time, bool IsNominal)
    {
        /// <summary>大約的長度，用來估計要產生的範圍。</summary>
        public TimeSpan Approximate => TimeSpan.FromDays(Days) + Time;

        public static SlotLength Exact(TimeSpan time) => new(0, time, false);

        public static SlotLength Nominal(int days, TimeSpan time) => new(days, time, true);

        public static SlotLength OfDays(int days) => new(days, TimeSpan.Zero, true);
    }

    /// <summary>一個 <c>THISANDFUTURE</c>：它的位置（牆上時間）、之後的位置的位移與長度，以及提供內容的元件。</summary>
    private sealed record FutureRange(DateTime Wall, TimeSpan Shift, CalendarEventComponent Component, SlotLength Length);

    /// <summary>一次展開中共用的狀態。</summary>
    private sealed class ExpansionState(CalendarWindow window, DateTimeZone local, ExpansionBudget budget, bool all, CancellationToken cancellationToken)
    {
        public CalendarWindow Window { get; } = window;

        public DateTimeZone Local { get; } = local;

        public ExpansionBudget Budget { get; } = budget;

        public bool All { get; } = all;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        /// <summary>已經處理過的位置（包括被去掉與不在視窗中的）。</summary>
        public HashSet<DateTime> Processed { get; } = [];

        /// <summary>已經由只寫日期的例外取代的日子。</summary>
        public HashSet<DateOnly> Days { get; } = [];

        public bool Limited { get; set; }

        /// <summary>評估到結束的規則（有限而且在上限內走完）。</summary>
        public HashSet<RuleEvaluation> Exhausted { get; } = [];
    }
}
