using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Infrastructure.Invites;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>編輯的目標：一個事件、系列的某一次或只有例外的資源中的一個例外，以及讀出的時間與提供欄位的元件。</summary>
internal sealed class EventTarget
{
    /// <summary>那一次的識別（<c>RECURRENCE-ID</c> 的形式）；不重複的事件為 <see langword="null"/>。</summary>
    public CalendarTime? Occurrence { get; init; }

    /// <summary>目標自己的元件：例外、只有例外的資源中的那一個，或不重複的事件；系列中沒有例外的那一次為 <see langword="null"/>。</summary>
    public EventComponent? Own { get; init; }

    /// <summary>提供時間以外欄位的元件：自己的元件，否則是系列（或涵蓋那一次的 <c>THISANDFUTURE</c> 例外）。</summary>
    public required EventComponent Source { get; init; }

    /// <summary>開始的寫法（自己的元件或提供欄位的元件的 <c>DTSTART</c>）。</summary>
    public required TimeForm Form { get; init; }

    public required CalendarTime Start { get; init; }

    public required CalendarTime End { get; init; }
}

/// <summary>
/// 元件的時間：用到時才讀取並記下（有數千個例外時，大多數的操作只需要其中幾個）。值無法讀取時擲出格式的例外，引擎以無法解讀回答。
/// </summary>
internal sealed class ComponentTimesLookup(EventReader reader)
{
    private readonly Dictionary<IcalBlock, ComponentTimes> _times = new(ReferenceEqualityComparer.Instance);

    public ComponentTimes this[IcalBlock block]
    {
        get
        {
            if (!_times.TryGetValue(block, out ComponentTimes? times))
            {
                times = reader.Times(new EventComponent(block)) ?? throw new FormatException("A time of the event cannot be read.");
                _times[block] = times;
            }

            return times;
        }
    }
}

/// <summary>
/// 一份可以編輯的原文：逐行的模型（寫出用）、一個 <c>UID</c> 的系列與例外、檔案的時區層，以及我的角色。
/// </summary>
/// <remarks>
/// 不以程式庫讀取整份原文：一份接近大小上限、有數千個例外的原文，程式庫讀取一次就要數百毫秒。
/// 值直接從行讀取，時區只讀取檔內的 <c>VTIMEZONE</c>（經過展開的整理，觀測與日期的數量有上限），
/// 系列的位置以只含系列的縮小原文交給展開判斷。
/// </remarks>
internal sealed class EditableResource
{
    private CalendarRecurrenceRule? _rule;
    private bool _ruleRead;
    private SeriesSlots? _slots;
    private SeriesSlots? _displaySlots;
    private HashSet<DateTime>? _excludedWalls;
    private HashSet<DateOnly>? _excludedDays;

    private readonly Dictionary<IcalBlock, CalendarTime> _identifiers = new(ReferenceEqualityComparer.Instance);

    private EditableResource(IcalDocument document, string uid, CalendarEditContext context, EventReader reader, List<EventComponent> components)
    {
        Document = document;
        Uid = uid;
        Context = context;
        Reader = reader;
        Times = new ComponentTimesLookup(reader);
        Master = components.Where(component => !component.HasRecurrenceId)
            .Select((component, index) => (component, index))
            .OrderBy(item => item.component.Sequence).ThenBy(item => item.index)
            .LastOrDefault().component;
        Exceptions = [.. components.Where(component => component.HasRecurrenceId)];
        Role = RoleOf(Master ?? components[0], context);
    }

    public IcalDocument Document { get; }

    public IcalBlock Root => Document.Root;

    public string Uid { get; }

    public CalendarEditContext Context { get; }

    public EventReader Reader { get; }

    /// <summary>每個元件的時間（讀取時的內容），用到時才讀取。</summary>
    public ComponentTimesLookup Times { get; }

    /// <summary>系列（沒有 <c>RECURRENCE-ID</c> 的元件；有多個時取序號最大的、序號相同取較後面的）；只有例外的資源為 <see langword="null"/>。</summary>
    public EventComponent? Master { get; }

    /// <summary>有 <c>RECURRENCE-ID</c> 的元件，依原文的順序。</summary>
    public List<EventComponent> Exceptions { get; }

    public CalendarEventRole Role { get; }

    public ComponentTimes? MasterTimes => Master is null ? null : Times[Master.Block];

    /// <summary>系列有重複的規則或日期。</summary>
    public bool IsRecurring => Master?.IsRecurring == true;

    /// <summary>有涵蓋那一次及之後所有發生的例外（<c>RANGE=THISANDFUTURE</c>）。</summary>
    public bool HasThisAndFuture => Exceptions.Any(IsThisAndFuture);

    /// <summary>
    /// 目標自己的元件是 <c>THISANDFUTURE</c> 的例外（範圍的起點）：它的時間與欄位也是之後每一次的時間與欄位，
    /// 寫入或去掉它都會改到之後的發生。
    /// </summary>
    public static bool StartsRange(EventTarget target) => target.Own is { } own && IsThisAndFuture(own);

    private static bool IsThisAndFuture(EventComponent component) =>
        component.First("RECURRENCE-ID") is { } line && EventReader.IsThisAndFuture(line);

    /// <summary>檔案中的時區定義。</summary>
    public IEnumerable<IcalBlock> Zones => Root.Blocks.Where(block => block.Is("VTIMEZONE"));

    /// <summary>系列的 <c>RRULE</c> 的行。</summary>
    public List<IcalLine> Rules => Master is null ? [] : [.. Master.All("RRULE")];

    /// <summary>系列的規則可以以介面表示時的規則；不重複或不能表示時為 <see langword="null"/>。</summary>
    public CalendarRecurrenceRule? Rule
    {
        get
        {
            if (!_ruleRead)
            {
                _ruleRead = true;
                _rule = Master is not null && Rules is [{ Value: { } value }] && !Master.All("RDATE").Any() && !Master.All("EXRULE").Any()
                    ? RecurrenceRules.Represent(RuleValue.Parse(value), MasterTimes!.Form, Context.LocalZone)
                    : null;
            }

            return _rule;
        }
    }

    /// <summary>規則可以以介面編輯：不重複的事件（可以加上規則），或規則可以表示。只有例外的資源不可以。</summary>
    public bool RuleEditable => Master is not null && (!IsRecurring || Rule is not null);

    /// <summary>
    /// 讀取原文中 <paramref name="uid"/> 的事件。原文太大、結構錯誤或值無法讀取時是無法解讀；沒有這個 <c>UID</c> 的事件時是找不到。
    /// 沒有 <c>DTSTART</c> 的事件元件與解析一樣略過。
    /// </summary>
    public static (EditableResource? Resource, CalendarApplyStatus Failure) Load(string text, string uid, CalendarEditContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(context);
        if (text.Length == 0 || text.Length > CalendarResourceParser.MaxLength || IcalDocument.Parse(text) is not { } document)
        {
            return (null, CalendarApplyStatus.Unreadable);
        }

        if (ZonesOf(document.Root) is not { } zones)
        {
            return (null, CalendarApplyStatus.Unreadable);
        }

        var reader = new EventReader(zones);
        List<EventComponent> components = [];
        foreach (IcalBlock block in document.Root.Blocks.Where(block => block.Is("VEVENT")))
        {
            var component = new EventComponent(block);
            if (string.Equals(component.Uid, uid, StringComparison.Ordinal) && component.First("DTSTART") is not null)
            {
                components.Add(component);
            }
        }

        if (components.Count == 0)
        {
            return (null, CalendarApplyStatus.NotFound);
        }

        // 系列的時間一定用得到，先讀取：無法讀取的原文在這裡就是無法解讀；例外的時間用到時才讀取
        var resource = new EditableResource(document, uid, context, reader, components);
        return resource.Master is { } master && reader.Times(master) is null ? (null, CalendarApplyStatus.Unreadable) : (resource, CalendarApplyStatus.Applied);
    }

    /// <summary>
    /// 檔內的時區定義交給時區層：只取 <c>VTIMEZONE</c>，經過展開的整理（觀測與日期的數量有上限）再讀取；無法讀取時為 <see langword="null"/>。
    /// </summary>
    public static CalendarTimeZoneResolver? ZonesOf(IcalBlock root)
    {
        var text = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n");
        foreach (IcalBlock zone in root.Blocks.Where(block => block.Is("VTIMEZONE")))
        {
            zone.WriteTo(text);
        }

        text.Append("END:VCALENDAR\r\n");
        try
        {
            IcalCalendar? calendar = IcalText.Load(RecurrenceText.Split(text.ToString()).Recurrence);
            return new CalendarTimeZoneResolver(calendar ?? new IcalCalendar());
        }
        catch (Exception exception) when (CalendarInviteParser.IsParseFailure(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// 編輯的目標：<paramref name="occurrence"/> 是重複事件的那一次（重複的系列沒有指定時是第一次）。
    /// 那一次不在系列中、被排除，或事件已不是重複的時為 <see langword="null"/>。
    /// </summary>
    public EventTarget? Target(CalendarTime? occurrence)
    {
        if (Master is null)
        {
            EventComponent? orphan = occurrence is { } wanted ? ExceptionAt(wanted) : Exceptions.FirstOrDefault();
            if (orphan is null)
            {
                return null;
            }

            ComponentTimes own = Times[orphan.Block];
            return new EventTarget { Occurrence = own.RecurrenceId, Own = orphan, Source = orphan, Form = own.Form, Start = own.Start, End = own.End };
        }

        ComponentTimes series = MasterTimes!;
        if (!IsRecurring)
        {
            return occurrence is null
                ? new EventTarget { Own = Master, Source = Master, Form = series.Form, Start = series.Start, End = series.End }
                : null;
        }

        CalendarTime slot = occurrence ?? series.Start;
        if (Slot(slot) is not { } found)
        {
            return null;
        }

        if (ExceptionAt(slot) is { } exception)
        {
            ComponentTimes own = Times[exception.Block];
            return new EventTarget { Occurrence = found.RecurrenceId, Own = exception, Source = exception, Form = own.Form, Start = own.Start, End = own.End };
        }

        SeriesOccurrence shown = Display(slot) ?? found;
        EventComponent source = shown.Component.RecurrenceId is { } rangeId
            ? Exceptions.LastOrDefault(item => item.First("RECURRENCE-ID") is { } line && EventReader.IsThisAndFuture(line) && FieldComparison.SameOccurrence(IdentifierOf(item), rangeId)) ?? Master
            : Master;
        return new EventTarget { Occurrence = found.RecurrenceId, Source = source, Form = Times[source.Block].Form, Start = shown.Start, End = shown.End };
    }

    /// <summary>目標的欄位值（看到的值與目前的值都以它計算）。</summary>
    public CalendarEventFields FieldsOf(EventTarget target)
    {
        EventComponent source = target.Source;
        bool allDay = target.Start.Kind == CalendarTimeKind.Date;
        string organizer = EventGuests.OrganizerAddress(source) is { Length: > 0 } address ? address : Master is null ? string.Empty : EventGuests.OrganizerAddress(Master);
        return new CalendarEventFields
        {
            Summary = EventReader.Summary(source),
            Location = EventReader.Location(source),
            Description = EventReader.Description(source),
            Start = target.Start,
            End = target.End,
            TimeZone = allDay ? null : target.Form.DisplayZone,
            Transparency = EventReader.Transparency(source),
            Guests = EventGuests.Guests(source, organizer, Context.MyAddresses, excludeMe: Role == CalendarEventRole.Organizer),
            Alarms = EventAlarms.Read(source.Block, allDay).Alarms,
            Recurrence = Rule,
        };
    }

    /// <summary>系列的那一次（位置）：不在系列中或被排除時為 <see langword="null"/>。只用於重複的系列。</summary>
    public SeriesOccurrence? Slot(CalendarTime slot) => Slots?.Find(slot) is { } found && !IsExcluded(slot) ? found : null;

    /// <summary>系列的位置的判斷（只含時區與系列元件的縮小原文）；只用於重複的系列，無法展開時為 <see langword="null"/>。</summary>
    public SeriesSlots? Slots => _slots ??= SeriesSlots.Create(Zones, Master!.Block, untilZone: Context.LocalZone);

    /// <summary>
    /// 位置被 <c>EXDATE</c> 排除（以原文的每個值判斷；展開只採用前面一部分的值）。與展開相同，以系列的牆上時間比對：
    /// 計時的系列中只寫日期的值排除那一天的每一次。
    /// </summary>
    public bool IsExcluded(CalendarTime slot)
    {
        TimeForm form = MasterTimes!.Form;
        if (_excludedWalls is null || _excludedDays is null)
        {
            _excludedWalls = [];
            _excludedDays = [];
            foreach ((_, CalendarTime time) in Reader.Dates(Master!, "EXDATE"))
            {
                if (time.Kind == CalendarTimeKind.Date && form.IsTimed)
                {
                    _excludedDays.Add(time.Date!.Value);
                }
                else
                {
                    _excludedWalls.Add(form.Wall(time, TimeOnly.MinValue));
                }
            }
        }

        DateTime wall = form.Wall(slot, TimeOnly.FromDateTime(MasterTimes.StartWall));
        return _excludedWalls.Contains(wall) || (form.IsTimed && _excludedDays.Contains(DateOnly.FromDateTime(wall)));
    }

    /// <summary>那一次的例外（同一個識別有多個時取序號最大的、序號相同取較後面的；只寫日期的識別只在沒有更確切的時採用）。</summary>
    public EventComponent? ExceptionAt(CalendarTime slot) =>
        Exceptions
            .Select((component, index) => (component, index, id: IdentifierOf(component)))
            .Where(item => FieldComparison.SameOccurrence(item.id, slot))
            .OrderBy(item => item.id.Kind == slot.Kind || slot.Kind == CalendarTimeKind.Date ? 1 : 0)
            .ThenBy(item => item.component.Sequence)
            .ThenBy(item => item.index)
            .LastOrDefault().component;

    /// <summary>
    /// 例外的識別（<c>RECURRENCE-ID</c>）：只讀取這一行，有數千個例外時比讀取每個例外的所有時間快得多。值無法讀取時擲出格式的例外（無法解讀）。
    /// </summary>
    public CalendarTime IdentifierOf(EventComponent exception)
    {
        if (!_identifiers.TryGetValue(exception.Block, out CalendarTime id))
        {
            id = (exception.First("RECURRENCE-ID") is { } line ? Reader.TimeOf(line) : null) ?? throw new FormatException("The identifier of an exception cannot be read.");
            _identifiers[exception.Block] = id;
        }

        return id;
    }

    /// <summary>
    /// 目標是系列的第一次：系列的開始（沒有被排除時）或 <c>RDATE</c> 中沒有比它更早的發生，規則的位置中也沒有。
    /// 無法判斷時傳回 <see langword="null"/>。
    /// </summary>
    public bool? IsFirst(CalendarTime slot)
    {
        if (!IsRecurring)
        {
            return true;
        }

        DateTimeOffset key = SeriesSlots.Key(slot);
        DateTimeOffset start = SeriesSlots.Key(MasterTimes!.Start);
        if (start < key && !IsExcluded(MasterTimes.Start))
        {
            return false;
        }

        DateTimeOffset earliest = Reader.Dates(Master!, "RDATE").Select(item => SeriesSlots.Key(item.Time)).Append(start).Min();
        if (earliest >= key)
        {
            return true;
        }

        List<CalendarTime>? before = Slots?.Members(earliest, key, id => !IsExcluded(id));
        return before is null ? null : !before.Any(id => !IsExcluded(id));
    }

    /// <summary>
    /// 涵蓋 <c>THISANDFUTURE</c> 的那一次的顯示：有這種例外時，以系列與它們一起展開；沒有時為 <see langword="null"/>（顯示就是位置本身）。
    /// </summary>
    private SeriesOccurrence? Display(CalendarTime slot)
    {
        List<EventComponent> ranges = [.. Exceptions.Where(item => item.First("RECURRENCE-ID") is { } line && EventReader.IsThisAndFuture(line))];
        if (ranges.Count == 0)
        {
            return null;
        }

        TimeSpan reach = ranges.Select(item => Times[item.Block]).Select(times => (SeriesSlots.Key(times.Start) - SeriesSlots.Key(times.RecurrenceId!.Value)).Duration()).Max();
        _displaySlots ??= SeriesSlots.Create(Zones, Master!.Block, ranges.Select(item => item.Block), Context.LocalZone);
        return _displaySlots?.Find(slot, reach);
    }

    /// <summary>
    /// 我的角色：行事曆不能寫入時唯讀；沒有主辦人或主辦人是我時是主辦人；主辦人是別人而我是與會者時是來賓；其他唯讀。
    /// </summary>
    private static CalendarEventRole RoleOf(EventComponent main, CalendarEditContext context)
    {
        if (!context.CalendarWritable)
        {
            return CalendarEventRole.ReadOnly;
        }

        string? organizer = main.First("ORGANIZER")?.Value;
        if (string.IsNullOrWhiteSpace(organizer) || EventGuests.IsMe(organizer, context.MyAddresses))
        {
            return CalendarEventRole.Organizer;
        }

        return EventGuests.Attendees(main).Any(attendee => EventGuests.IsMe(attendee.Line.Value, context.MyAddresses))
            ? CalendarEventRole.Guest
            : CalendarEventRole.ReadOnly;
    }
}
