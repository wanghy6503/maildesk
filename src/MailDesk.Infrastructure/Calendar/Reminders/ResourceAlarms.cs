using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;
using IcalCalendar = Ical.Net.Calendar;
using IcalDuration = Ical.Net.DataTypes.Duration;

namespace MailDesk.Infrastructure.Calendar.Reminders;

/// <summary>提醒的觸發相對於什麼。</summary>
internal enum AlarmAnchor
{
    /// <summary>相對那一次發生的開始。</summary>
    Start,

    /// <summary>相對那一次發生的結束（<c>RELATED=END</c>）。</summary>
    End,

    /// <summary>絕對的時刻（<c>VALUE=DATE-TIME</c>）。</summary>
    Absolute,
}

/// <summary>
/// 一個提醒的觸發：相對的時間長度分成名目上的天數（週與天，在牆上時間中加減）與確切的時、分、秒；絕對的時刻帶 <c>Z</c> 時是 UTC，
/// 不帶時以本機時區解讀。
/// </summary>
internal sealed record AlarmTrigger(AlarmAnchor Anchor, int Days, TimeSpan Exact, DateTime At, bool AtIsUtc);

/// <summary>一個事件元件的提醒，以及名目上的天數要在哪個時區中計算（開始的時區；浮動、全天或 UTC 時為 <see langword="null"/>）。</summary>
internal sealed record ComponentAlarms(IReadOnlyList<AlarmTrigger> Triggers, DateTimeZone? Zone);

/// <summary>
/// 一份原文中每個事件的提醒：直接讀取 <c>VALARM</c> 的行。處理動作是顯示或音效的提醒，觸發可以是相對開始、相對結束或絕對時間；
/// 重複（<c>REPEAT</c> 與 <c>DURATION</c>）只取第一次；寄信、沒有動作的佔位與不認得的動作不處理，觸發無法讀取的略過。
/// </summary>
/// <remarks>
/// 例外以 <c>RECURRENCE-ID</c> 對應到那一次發生，其他的發生取系列的提醒（同一個 <c>UID</c> 有多個系列元件時取序號最大、序號相同取較後面的，
/// 與編輯相同）。<c>RANGE=THISANDFUTURE</c> 的例外與檢視的展開相同，也套用到之後的發生（直到下一個這種例外）。
/// 不可變，可以在執行緒之間共用。
/// </remarks>
internal sealed class ResourceAlarms
{
    /// <summary>觸發的時間長度的上限（天）。</summary>
    private const long MaxDays = 36_500;

    private static readonly ResourceAlarms None = new([]);

    private readonly Dictionary<string, EventAlarms> _events;

    private ResourceAlarms(Dictionary<string, EventAlarms> events) => _events = events;

    /// <summary>原文中沒有任何要處理的提醒。</summary>
    public bool IsEmpty => _events.Count == 0;

    /// <summary>
    /// 讀取一份原文。太大、結構錯誤或時區定義無法讀取時當作沒有提醒（那個資源的錯誤不影響其他資源）。
    /// 沒有任何 <c>VALARM</c> 的原文不讀取時區定義。
    /// </summary>
    public static ResourceAlarms Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text.Length > CalendarResourceParser.MaxLength || IcalDocument.Parse(text) is not { } document)
        {
            return None;
        }

        List<EventComponent> components = [];
        foreach (IcalBlock block in document.Root.Blocks.Where(block => block.Is("VEVENT")))
        {
            var component = new EventComponent(block);
            if (component.Uid is not null && component.First("DTSTART") is not null)
            {
                components.Add(component);
            }
        }

        if (!components.Any(component => component.Block.Blocks.Any(block => block.Is("VALARM"))))
        {
            return None;
        }

        var reader = new EventReader(EditableResource.ZonesOf(document.Root) ?? new CalendarTimeZoneResolver(new IcalCalendar()));
        Dictionary<string, EventAlarms> events = new(StringComparer.Ordinal);
        foreach (IGrouping<string, EventComponent> group in components.GroupBy(component => component.Uid!, StringComparer.Ordinal))
        {
            EventComponent? master = group.Where(component => !component.HasRecurrenceId)
                .Select((component, index) => (component, index))
                .OrderBy(item => item.component.Sequence).ThenBy(item => item.index)
                .LastOrDefault().component;
            CalendarTimeKind? seriesKind = master?.First("DTSTART") is { } seriesStart ? reader.TimeOf(seriesStart)?.Kind : null;
            List<ExceptionAlarms> exceptions = [];
            foreach (EventComponent exception in group.Where(component => component.HasRecurrenceId))
            {
                IcalLine identifier = exception.First("RECURRENCE-ID")!;
                if (reader.TimeOf(identifier) is { } id)
                {
                    // 與展開相同：開始的種類（全天、浮動、確切的時刻）與系列相同的 THISANDFUTURE 才套用到之後的發生
                    bool range = EventReader.IsThisAndFuture(identifier) && seriesKind is { } kind && reader.TimeOf(exception.First("DTSTART")!)?.Kind == kind;
                    exceptions.Add(new ExceptionAlarms(id, exception.Sequence, Of(exception, reader), range));
                }
            }

            events[group.Key] = new EventAlarms(master is null ? null : Of(master, reader), exceptions);
        }

        return new ResourceAlarms(events);
    }

    /// <summary>
    /// 一次發生適用的提醒：有對應的例外時取例外的（同一個識別有多個時取序號最大的）；沒有時取在它之前最近的 <c>THISANDFUTURE</c> 例外的
    /// （那個例外沒有提醒時就是沒有提醒）；都沒有時取系列的。這個 <c>UID</c> 不在原文中時為 <see langword="null"/>。
    /// </summary>
    public ComponentAlarms? For(string uid, CalendarTime? recurrenceId)
    {
        ArgumentNullException.ThrowIfNull(uid);
        if (!_events.TryGetValue(uid, out EventAlarms? alarms))
        {
            return null;
        }

        if (recurrenceId is { } wanted)
        {
            if (Latest(alarms.Exceptions.Where(item => FieldComparison.SameOccurrence(item.Id, wanted))) is { } found)
            {
                return found.Alarms;
            }

            if (alarms.Master is not null && Covering(alarms.Exceptions, wanted) is { } range)
            {
                return range.Alarms;
            }
        }

        return alarms.Master ?? (recurrenceId is null ? alarms.Exceptions.Select(item => item.Alarms).FirstOrDefault() : null);
    }

    /// <summary>
    /// 一次發生的一個提醒的觸發時刻。名目上的天數：計時的事件在開始的時區中加到牆上時間（跨日光節約時間的一天仍是同一個牆上時間），
    /// 時、分、秒是確切的長度；全天與浮動的事件整個在牆上時間中計算，再以本機時區解讀（全天事件「當天上午 9 點」永遠是上午 9 點）。
    /// 超出可以表示的範圍時為 <see langword="null"/>。
    /// </summary>
    public static DateTimeOffset? TriggerOf(AlarmTrigger trigger, ComponentAlarms component, CalendarOccurrence occurrence, DateTimeZone local)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(local);
        try
        {
            if (trigger.Anchor == AlarmAnchor.Absolute)
            {
                return trigger.AtIsUtc
                    ? new DateTimeOffset(DateTime.SpecifyKind(trigger.At, DateTimeKind.Unspecified), TimeSpan.Zero)
                    : local.AtLeniently(LocalDateTime.FromDateTime(trigger.At)).ToDateTimeOffset();
            }

            bool start = trigger.Anchor == AlarmAnchor.Start;
            CalendarTime anchor = start ? occurrence.Start : occurrence.End;
            DateTimeOffset moment = start ? occurrence.StartsAt : occurrence.EndsAt;
            if (anchor.Kind == CalendarTimeKind.Instant)
            {
                if (trigger.Days == 0)
                {
                    return moment + trigger.Exact;
                }

                DateTimeZone zone = component.Zone ?? DateTimeZone.ForOffset(Offset.FromTimeSpan(anchor.Instant!.Value.Offset));
                LocalDateTime wall = Instant.FromDateTimeOffset(moment).InZone(zone).LocalDateTime.PlusDays(trigger.Days);
                return (zone.AtLeniently(wall).ToInstant() + NodaTime.Duration.FromTimeSpan(trigger.Exact)).ToDateTimeOffset();
            }

            DateTime origin = anchor.Date is { } day ? day.ToDateTime(TimeOnly.MinValue) : anchor.Floating!.Value;
            DateTime shifted = origin.AddDays(trigger.Days) + trigger.Exact;
            return local.AtLeniently(LocalDateTime.FromDateTime(shifted)).ToDateTimeOffset();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>同一個識別的例外中序號最大的（序號相同取原文中較後面的）；沒有時為 <see langword="null"/>。</summary>
    private static ExceptionAlarms? Latest(IEnumerable<ExceptionAlarms> exceptions) =>
        exceptions.OrderBy(item => item.Sequence).LastOrDefault();

    /// <summary>
    /// 涵蓋 <paramref name="wanted"/> 的 <c>THISANDFUTURE</c> 例外：每個識別取序號最大的例外，其中帶 <c>THISANDFUTURE</c>、識別與那一次是同一種時間
    /// 而且早於它的，取最晚的一個（與展開相同，之後的發生取它的時間與內容）。沒有時為 <see langword="null"/>。
    /// </summary>
    private static ExceptionAlarms? Covering(List<ExceptionAlarms> exceptions, CalendarTime wanted)
    {
        DateTimeOffset key = SeriesSlots.Key(wanted);
        ExceptionAlarms? covering = null;
        foreach (ExceptionAlarms exception in exceptions)
        {
            if (!exception.IsThisAndFuture || exception.Id.Kind != wanted.Kind || SeriesSlots.Key(exception.Id) >= key
                || (covering is { } best && SeriesSlots.Key(best.Id) >= SeriesSlots.Key(exception.Id))
                || !ReferenceEquals(Latest(exceptions.Where(item => FieldComparison.SameOccurrence(item.Id, exception.Id))), exception))
            {
                continue;
            }

            covering = exception;
        }

        return covering;
    }

    private static ComponentAlarms Of(EventComponent component, EventReader reader)
    {
        List<AlarmTrigger> triggers = [];
        foreach (IcalBlock alarm in component.Block.Blocks.Where(block => block.Is("VALARM")))
        {
            if (Trigger(alarm) is { } trigger && !triggers.Contains(trigger))
            {
                triggers.Add(trigger);
            }
        }

        DateTimeZone? zone = null;
        if (triggers.Count > 0 && component.First("DTSTART") is { Value: { } start } line)
        {
            string value = start.Trim();
            zone = value.EndsWith('Z') || value.EndsWith('z') ? DateTimeZone.Utc : reader.Zones.Resolve(EventReader.ZoneOf(line));
        }

        return new ComponentAlarms(triggers, zone);
    }

    /// <summary>一個 <c>VALARM</c> 的觸發；不是顯示或音效的提醒、或觸發無法讀取時為 <see langword="null"/>。</summary>
    private static AlarmTrigger? Trigger(IcalBlock alarm)
    {
        string? action = alarm.Lines.FirstOrDefault(line => line.Is("ACTION"))?.Value?.Trim();
        if (action is null || !(action.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) || action.Equals("AUDIO", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (alarm.Lines.FirstOrDefault(line => line.Is("TRIGGER")) is not { Value: { } text } trigger)
        {
            return null;
        }

        string value = text.Trim();
        if (trigger.ParameterValues("VALUE").Any(kind => kind.Trim().Equals("DATE-TIME", StringComparison.OrdinalIgnoreCase)))
        {
            return IcalValues.TryParse(value, out DateTime wall, out bool hasTime, out bool isUtc) && hasTime
                ? new AlarmTrigger(AlarmAnchor.Absolute, 0, TimeSpan.Zero, wall, isUtc)
                : null;
        }

        if (IcalDuration.Parse(value) is not { } duration)
        {
            return null;
        }

        // 長度超過一百年的提醒沒有意義，也避免換算時溢位
        long days = ((duration.Weeks ?? 0) * 7L) + (duration.Days ?? 0);
        long seconds = ((duration.Hours ?? 0) * 3600L) + ((duration.Minutes ?? 0) * 60L) + (duration.Seconds ?? 0);
        if (Math.Abs(days) > MaxDays || Math.Abs(seconds) > MaxDays * 86_400L)
        {
            return null;
        }

        bool end = trigger.ParameterValues("RELATED").Any(related => related.Trim().Equals("END", StringComparison.OrdinalIgnoreCase));
        return new AlarmTrigger(end ? AlarmAnchor.End : AlarmAnchor.Start, (int)days, TimeSpan.FromSeconds(seconds), default, false);
    }

    /// <summary>一個 <c>UID</c> 的系列與例外的提醒（例外依原文中的順序）。</summary>
    private sealed record EventAlarms(ComponentAlarms? Master, List<ExceptionAlarms> Exceptions);

    /// <summary>一個例外：識別、序號、提醒，以及它是否套用到之後的發生（開始的種類與系列相同的 <c>THISANDFUTURE</c>）。</summary>
    private sealed record ExceptionAlarms(CalendarTime Id, int Sequence, ComponentAlarms Alarms, bool IsThisAndFuture);
}
