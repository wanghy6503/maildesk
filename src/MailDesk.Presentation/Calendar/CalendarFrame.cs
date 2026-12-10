using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 一次查詢的結果排好版的畫面：期間、依時間排列的事件，以及目前的檢視需要的日子、格線上的段落、月的格子或議程的列。
/// 在背景建立，建立好之後一次換上，結果到達之前畫面保留上一次的內容。
/// </summary>
internal sealed class CalendarFrame
{
    private CalendarFrame(
        CalendarPeriod period,
        DateOnly visibleStart,
        DateOnly visibleEnd,
        string title,
        IReadOnlyList<CalendarEventItemViewModel> ordered,
        IReadOnlyList<CalendarEventItemViewModel>? all = null)
    {
        All = all ?? ordered;
        Period = period;
        VisibleStart = visibleStart;
        VisibleEnd = visibleEnd;
        Title = title;
        Ordered = ordered;
    }

    public CalendarPeriod Period { get; }

    public DateOnly VisibleStart { get; }

    public DateOnly VisibleEnd { get; }

    public string Title { get; }

    /// <summary>期間中所有的事件（包括日與週檢視中以「還有 N 個」代表的），依 <see cref="Ordered"/> 的順序。</summary>
    public IReadOnlyList<CalendarEventItemViewModel> All { get; }

    /// <summary>畫面上的事件，依第一天、全天與多日的在前、開始時刻、結束時刻與標題排列：方向鍵依這個順序移動。</summary>
    public IReadOnlyList<CalendarEventItemViewModel> Ordered { get; }

    public IReadOnlyList<CalendarDayViewModel> Days { get; private init; } = [];

    public IReadOnlyList<CalendarTimedSegment> Segments { get; private init; } = [];

    public IReadOnlyList<CalendarMonthCellViewModel> MonthCells { get; private init; } = [];

    public IReadOnlyList<CalendarAgendaRow> AgendaRows { get; private init; } = [];

    /// <summary>
    /// 沿用的事件保留幾個畫面：不在畫面上的事件在之後這麼多個畫面中還可以被沿用（例如日、週、月、議程互換之後回到週或議程，
    /// 日檢視的畫面只有一天的事件、議程還有月格線之後的日子，那些事件仍然沿用原本的物件與元素）。
    /// </summary>
    public const int KnownFrames = 8;

    /// <summary>
    /// 最近幾個畫面中的事件依鍵查詢（同一個鍵出現不只一次時是第一個），以及它多少個畫面之前還在畫面上（這個畫面中的是 0）；
    /// 下一次建立畫面時以它找出可以沿用的事件。
    /// </summary>
    public IReadOnlyDictionary<CalendarEventKey, CalendarKnownEvent> Known { get; private set; } = new Dictionary<CalendarEventKey, CalendarKnownEvent>();

    /// <summary>
    /// 沿用的事件與它的新內容：換上畫面之前在介面執行緒上以 <see cref="CalendarEventItemViewModel.Update"/> 套用。
    /// </summary>
    public IReadOnlyList<(CalendarEventItemViewModel Target, CalendarEventItemViewModel Source)> Updates { get; private set; } = [];

    /// <summary>
    /// 建立畫面。只讀取參數，可以在任何執行緒上執行。與 <paramref name="previous"/>（上一個畫面的 <see cref="Known"/>）中
    /// 同一次發生的事件沿用原本的物件（只取用參考，不讀取它的內容；新的內容放在 <see cref="Updates"/>，由介面執行緒套用），
    /// 畫面上的元素、選取與焦點因此不會因為重新查詢或切換而重建。
    /// </summary>
    public static CalendarFrame Build(
        CalendarPeriod period,
        DayOfWeek firstDayOfWeek,
        IReadOnlyList<CalendarOccurrence> occurrences,
        IReadOnlyDictionary<CalendarId, CalendarInfo> calendars,
        IReadOnlyDictionary<AccountId, string> accounts,
        TimeZoneInfo zone,
        DateOnly today,
        int monthCellCapacity,
        CultureInfo culture,
        IReadOnlyDictionary<CalendarEventKey, CalendarKnownEvent>? previous = null)
    {
        (DateOnly visibleStart, DateOnly visibleEnd) = CalendarPeriods.VisibleRange(period, firstDayOfWeek);
        List<CalendarEventItemViewModel> items = [];
        foreach (CalendarOccurrence occurrence in occurrences)
        {
            if (!calendars.TryGetValue(occurrence.Calendar, out CalendarInfo? calendar) || calendar.IsHidden)
            {
                continue;
            }

            (DateOnly first, DateOnly last) = DaysOf(occurrence, zone);
            if (last < visibleStart || first >= visibleEnd)
            {
                continue;
            }

            items.Add(new CalendarEventItemViewModel(
                occurrence,
                occurrence.Summary.Trim().Length > 0 ? occurrence.Summary.Trim() : CalendarStrings.Get("Event.Untitled"),
                ShortTime(occurrence, zone, first, last, culture),
                occurrence.IsAllDay ? null : TimeZoneInfo.ConvertTime(occurrence.StartsAt, zone).ToString("t", culture),
                calendar.Name,
                accounts.GetValueOrDefault(calendar.Account, string.Empty),
                CalendarColor.Of(calendar),
                first,
                last));
        }

        // 排序與排版都以新的內容計算；放進畫面的是沿用的物件（沒有可沿用的就是新的）
        List<CalendarEventItemViewModel> fresh = [.. items
            .OrderBy(item => Max(item.FirstDay, visibleStart))
            .ThenBy(item => item.IsAllDayOrMultiDay ? 0 : 1)
            .ThenBy(item => item.Occurrence.StartsAt)
            .ThenByDescending(item => item.Occurrence.EndsAt)
            .ThenBy(item => item.Title, StringComparer.CurrentCulture)];
        var reused = new Dictionary<CalendarEventItemViewModel, CalendarEventItemViewModel>(ReferenceEqualityComparer.Instance);
        var claimed = new HashSet<CalendarEventItemViewModel>(ReferenceEqualityComparer.Instance);
        var known = new Dictionary<CalendarEventKey, CalendarKnownEvent>();
        List<(CalendarEventItemViewModel Target, CalendarEventItemViewModel Source)> updates = [];
        foreach (CalendarEventItemViewModel item in fresh)
        {
            // 同一個鍵在同一個畫面中出現不只一次（資料不正常）時，只有第一個沿用
            if (previous is not null && previous.TryGetValue(item.Key, out CalendarKnownEvent old) && claimed.Add(old.Item))
            {
                reused[item] = old.Item;
                updates.Add((old.Item, item));
            }

            known.TryAdd(item.Key, new CalendarKnownEvent(reused.GetValueOrDefault(item, item), 0));
        }

        // 不在這個畫面上的事件再保留幾個畫面
        foreach ((CalendarEventKey key, CalendarKnownEvent entry) in previous ?? new Dictionary<CalendarEventKey, CalendarKnownEvent>())
        {
            if (entry.Age + 1 < KnownFrames && !claimed.Contains(entry.Item))
            {
                known.TryAdd(key, entry with { Age = entry.Age + 1 });
            }
        }

        CalendarEventItemViewModel Canonical(CalendarEventItemViewModel item) => reused.GetValueOrDefault(item, item);
        string title = TitleOf(period, culture);
        CalendarFrame frame = period.Mode switch
        {
            CalendarViewMode.Day or CalendarViewMode.Week => DayOrWeek(period, visibleStart, visibleEnd, title, fresh, zone, today, culture, Canonical),
            CalendarViewMode.Month => new CalendarFrame(period, visibleStart, visibleEnd, title, [.. fresh.Select(Canonical)])
            {
                MonthCells = BuildMonthCells(period, visibleStart, visibleEnd, fresh, today, monthCellCapacity, culture, Canonical),
            },
            _ => new CalendarFrame(period, visibleStart, visibleEnd, title, [.. fresh.Select(Canonical)])
            {
                AgendaRows = BuildAgendaRows(period, fresh, today, culture, Canonical),
            },
        };
        frame.Known = known;
        frame.Updates = updates;
        return frame;
    }

    /// <summary>
    /// 事件在本機的第一天與最後一天：全天的事件是它的日期（結束日不含）；計時的事件是開始與結束所在的日子，
    /// 剛好在午夜結束時不算那一天。
    /// </summary>
    public static (DateOnly First, DateOnly Last) DaysOf(CalendarOccurrence occurrence, TimeZoneInfo zone)
    {
        if (occurrence.IsAllDay && occurrence.Start.Date is { } startDate)
        {
            DateOnly endDate = occurrence.End.Date ?? startDate.AddDays(1);
            return (startDate, Max(startDate, endDate.AddDays(-1)));
        }

        DateTime start = TimeZoneInfo.ConvertTime(occurrence.StartsAt, zone).DateTime;
        DateTime end = TimeZoneInfo.ConvertTime(occurrence.EndsAt, zone).DateTime;
        DateOnly first = DateOnly.FromDateTime(start);
        DateOnly last = DateOnly.FromDateTime(end);
        if (end > start && end.TimeOfDay == TimeSpan.Zero)
        {
            last = last.AddDays(-1);
        }

        return (first, Max(first, last));
    }

    /// <summary>檢視上方的期間名稱。</summary>
    public static string TitleOf(CalendarPeriod period, CultureInfo culture) => period.Mode switch
    {
        CalendarViewMode.Day => period.Start.ToString("D", culture),
        CalendarViewMode.Month => period.Start.ToString("Y", culture),
        _ => CalendarStrings.Format("Title.Range", period.Start.ToString("d", culture), period.End.AddDays(-1).ToString("d", culture)),
    };

    private static string ShortTime(CalendarOccurrence occurrence, TimeZoneInfo zone, DateOnly first, DateOnly last, CultureInfo culture)
    {
        if (occurrence.IsAllDay)
        {
            return last > first
                ? CalendarStrings.Format("Time.Range", first.ToString("m", culture), last.ToString("m", culture))
                : CalendarStrings.Get("Time.AllDay");
        }

        DateTime start = TimeZoneInfo.ConvertTime(occurrence.StartsAt, zone).DateTime;
        DateTime end = TimeZoneInfo.ConvertTime(occurrence.EndsAt, zone).DateTime;
        if (end <= start)
        {
            return start.ToString("t", culture);
        }

        return last > first
            ? CalendarStrings.Format("Time.Range", start.ToString("m", culture) + " " + start.ToString("t", culture), end.ToString("m", culture) + " " + end.ToString("t", culture))
            : CalendarStrings.Format("Time.Range", start.ToString("t", culture), end.ToString("t", culture));
    }

    /// <summary>
    /// 日與週：每天的全天事件與格線上的段落都限定數量（放不下的以「還有 N 個」代表），元素的數量不隨事件數無限增加；
    /// 方向鍵只在畫面上看得到的事件之間移動。
    /// </summary>
    private static CalendarFrame DayOrWeek(
        CalendarPeriod period,
        DateOnly visibleStart,
        DateOnly visibleEnd,
        string title,
        List<CalendarEventItemViewModel> ordered,
        TimeZoneInfo zone,
        DateOnly today,
        CultureInfo culture,
        Func<CalendarEventItemViewModel, CalendarEventItemViewModel> canonical)
    {
        List<CalendarDayViewModel> days = BuildDays(period, ordered, today, culture, canonical);
        int columns = period.Mode == CalendarViewMode.Day ? CalendarViewModel.MaxDayColumns : CalendarViewModel.MaxWeekColumns;
        List<CalendarTimedSegment> segments = BuildSegments(period, ordered, zone, columns, canonical);
        HashSet<CalendarEventItemViewModel> shown = [.. days.SelectMany(day => day.AllDay), .. segments.Where(segment => segment.Item is not null).Select(segment => segment.Item!)];
        List<CalendarEventItemViewModel> all = [.. ordered.Select(canonical)];
        return new CalendarFrame(period, visibleStart, visibleEnd, title, [.. all.Where(shown.Contains)], all)
        {
            Days = days,
            Segments = segments,
        };
    }

    private static List<CalendarDayViewModel> BuildDays(
        CalendarPeriod period,
        List<CalendarEventItemViewModel> ordered,
        DateOnly today,
        CultureInfo culture,
        Func<CalendarEventItemViewModel, CalendarEventItemViewModel> canonical)
    {
        var days = new List<CalendarDayViewModel>();
        foreach (DateOnly day in period.Days())
        {
            List<CalendarEventItemViewModel> allDay = [.. ordered.Where(item => item.IsAllDay && item.FirstDay <= day && item.LastDay >= day)];
            int shown = allDay.Count <= CalendarViewModel.MaxAllDayRows ? allDay.Count : CalendarViewModel.MaxAllDayRows - 1;
            days.Add(new CalendarDayViewModel(
                day,
                CalendarStrings.Format("Day.Header", culture.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek), day.Day),
                day.ToString("D", culture),
                day == today,
                [.. allDay[..shown].Select(canonical)],
                allDay.Count - shown));
        }

        return days;
    }

    /// <summary>
    /// 計時事件在每一天的段落，與每一天各自的分欄排版。一群重疊的事件超過 <paramref name="maxColumns"/> 欄時，
    /// 前面的欄照常顯示，最後一欄是那一群中其餘事件的「還有 N 個」。
    /// </summary>
    private static List<CalendarTimedSegment> BuildSegments(
        CalendarPeriod period,
        List<CalendarEventItemViewModel> ordered,
        TimeZoneInfo zone,
        int maxColumns,
        Func<CalendarEventItemViewModel, CalendarEventItemViewModel> canonical)
    {
        var segments = new List<CalendarTimedSegment>();
        int index = 0;
        foreach (DateOnly day in period.Days())
        {
            DateTimeOffset dayStart = CalendarPeriods.StartOfDay(day, zone);
            DateTimeOffset dayEnd = CalendarPeriods.StartOfDay(day.AddDays(1), zone);
            List<(CalendarEventItemViewModel Item, double Start, double End)> pieces = [];
            foreach (CalendarEventItemViewModel item in ordered)
            {
                if (item.IsAllDay || item.FirstDay > day || item.LastDay < day)
                {
                    continue;
                }

                DateTimeOffset start = item.Occurrence.StartsAt > dayStart ? item.Occurrence.StartsAt : dayStart;
                DateTimeOffset end = item.Occurrence.EndsAt < dayEnd ? item.Occurrence.EndsAt : dayEnd;
                (double startMinute, double endMinute) = DisplayMinutes(start, end, dayStart, dayEnd, zone);
                pieces.Add((item, startMinute, endMinute));
            }

            IReadOnlyList<OverlapSlot> slots = CalendarOverlapLayout.Arrange([.. pieces.Select(piece => (piece.Start, piece.End))]);
            var hidden = new SortedDictionary<int, (double Start, double End, int Count)>();
            for (int i = 0; i < pieces.Count; i++)
            {
                OverlapSlot slot = slots[i];
                if (slot.Columns <= maxColumns || slot.Column < maxColumns - 1)
                {
                    OverlapSlot shown = slot.Columns <= maxColumns ? slot : slot with { Columns = maxColumns };
                    segments.Add(new CalendarTimedSegment(canonical(pieces[i].Item), index, pieces[i].Start, pieces[i].End, shown) { Date = day });
                }
                else
                {
                    (double start, double end, int count) = hidden.GetValueOrDefault(slot.Group, (double.MaxValue, double.MinValue, 0));
                    hidden[slot.Group] = (Math.Min(start, pieces[i].Start), Math.Max(end, pieces[i].End), count + 1);
                }
            }

            foreach ((int group, (double start, double end, int count)) in hidden)
            {
                segments.Add(new CalendarTimedSegment(null, index, start, end, new OverlapSlot(maxColumns - 1, maxColumns, group)) { Date = day, MoreCount = count });
            }

            index++;
        }

        return segments;
    }

    /// <summary>
    /// 一段時間在那一天的格線上的位置（從午夜起算的分鐘，以牆上時間計，所以日光節約時間的那一天仍然是 24 小時的格線）；
    /// 長度至少是最小的顯示長度，太接近午夜時往前移，不超出格線。
    /// </summary>
    internal static (double Start, double End) DisplayMinutes(DateTimeOffset start, DateTimeOffset end, DateTimeOffset dayStart, DateTimeOffset dayEnd, TimeZoneInfo zone)
    {
        const double DayMinutes = 24 * 60;
        double startMinute = start <= dayStart ? 0 : TimeZoneInfo.ConvertTime(start, zone).TimeOfDay.TotalMinutes;
        double endMinute = end >= dayEnd ? DayMinutes : TimeZoneInfo.ConvertTime(end, zone).TimeOfDay.TotalMinutes;
        endMinute = Math.Max(endMinute, startMinute + CalendarViewModel.MinimumDisplayMinutes);
        if (endMinute > DayMinutes)
        {
            endMinute = DayMinutes;
            startMinute = Math.Min(startMinute, DayMinutes - CalendarViewModel.MinimumDisplayMinutes);
        }

        return (startMinute, endMinute);
    }

    private static List<CalendarMonthCellViewModel> BuildMonthCells(
        CalendarPeriod period,
        DateOnly visibleStart,
        DateOnly visibleEnd,
        List<CalendarEventItemViewModel> ordered,
        DateOnly today,
        int capacity,
        CultureInfo culture,
        Func<CalendarEventItemViewModel, CalendarEventItemViewModel> canonical)
    {
        var cells = new List<CalendarMonthCellViewModel>();
        for (DateOnly day = visibleStart; day < visibleEnd; day = day.AddDays(1))
        {
            List<CalendarEventItemViewModel> entries = [.. ordered
                .Where(item => item.FirstDay <= day && item.LastDay >= day)
                .OrderBy(item => item.IsAllDayOrMultiDay ? 0 : 1)
                .ThenBy(item => item.Occurrence.StartsAt)];
            int shown = entries.Count <= capacity ? entries.Count : Math.Max(0, capacity - 1);
            string dayText = day.Day == 1 ? day.ToString("m", culture) : day.Day.ToString(culture);
            string name = entries.Count == 0
                ? day.ToString("D", culture)
                : CalendarStrings.Format("Month.DayName", day.ToString("D", culture), entries.Count);
            cells.Add(new CalendarMonthCellViewModel(day, dayText, name, period.Contains(day), day == today, [.. entries[..shown].Select(canonical)], entries.Count - shown));
        }

        return cells;
    }

    private static List<CalendarAgendaRow> BuildAgendaRows(
        CalendarPeriod period,
        List<CalendarEventItemViewModel> ordered,
        DateOnly today,
        CultureInfo culture,
        Func<CalendarEventItemViewModel, CalendarEventItemViewModel> canonical)
    {
        var rows = new List<CalendarAgendaRow>();
        foreach (DateOnly day in period.Days())
        {
            bool headed = false;
            foreach (CalendarEventItemViewModel item in ordered.Where(item => item.FirstDay <= day && item.LastDay >= day))
            {
                if (!headed)
                {
                    string date = day.ToString("D", culture);
                    rows.Add(CalendarAgendaRow.ForHeader(day, day == today ? CalendarStrings.Format("Agenda.Today", date) : date));
                    headed = true;
                }

                rows.Add(CalendarAgendaRow.ForItem(day, canonical(item)));
            }
        }

        return rows;
    }

    private static DateOnly Max(DateOnly first, DateOnly second) => first > second ? first : second;
}

/// <summary>最近的畫面中的一個事件，以及它多少個畫面之前還在畫面上（0 是最新的畫面）。</summary>
/// <param name="Item">事件。</param>
/// <param name="Age">離開畫面之後經過的畫面數。</param>
internal readonly record struct CalendarKnownEvent(CalendarEventItemViewModel Item, int Age);
