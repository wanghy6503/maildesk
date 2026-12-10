using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Writes;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>
/// 由 MailDesk 寄出邀請時的規劃者：依一次寫入之前與之後的原文、實際寫入的欄位與範圍，決定要寄的 <c>REQUEST</c> 與 <c>CANCEL</c>、
/// 收件者與內容。只在伺服器不代寄邀請、我是主辦人（事件有 <c>ORGANIZER</c> 而且是我）而且有其他與會者時寄出。
/// </summary>
/// <remarks>
/// <para>
/// 對應：建立有來賓的事件、以「所有的發生」修改來賓看得到的內容（含新增來賓）時對所有來賓寄整個事件的 <c>REQUEST</c>；
/// 「只有這一次」的修改寄只含那個例外的 <c>REQUEST</c>；分割的兩次（剩下的部分、截止的原系列）各寄整個事件的 <c>REQUEST</c>；
/// 被移除的來賓收到 <c>CANCEL</c>（其他來賓照樣收到更新）；刪除整個事件時對所有來賓寄 <c>CANCEL</c>（序號加一），
/// 刪除某一次時寄帶那一次的 <c>RECURRENCE-ID</c> 的 <c>CANCEL</c>，刪除之後的寄截止後的 <c>REQUEST</c>；
/// 只改提醒或「顯示為」時不寄。復原依寫入前後的內容比照修改、建立或刪除。
/// </para>
/// <para>
/// 內容以寫入的原文逐行組成（加上 <c>METHOD</c>、去掉提醒），收件者是來賓的 <c>mailto:</c> 位址（不含我與主辦人）。
/// 這是確認寫入的交易中呼叫的純函式：只讀取傳入的原文，不擲出例外（無法解讀時不寄）；同樣的輸入得到同樣的內容，
/// 只有刪除整個事件時的 <c>DTSTAMP</c> 取現在的時間。
/// </para>
/// </remarks>
public sealed class CalendarInvitationPlanner : ICalendarInvitationPlanner
{
    private readonly TimeProvider _time;
    private readonly CultureInfo? _culture;

    /// <param name="timeProvider">刪除整個事件時的 <c>DTSTAMP</c> 與摘要的本機時區。</param>
    /// <param name="culture">主旨與摘要的語言；沒有時是每次規劃時的介面文化（介面語言在啟動之後才套用）。</param>
    public CalendarInvitationPlanner(TimeProvider timeProvider, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
        _culture = culture;
    }

    private InvitationText Text => new(_culture ?? CultureInfo.CurrentUICulture, _time.LocalTimeZone);

    public IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Capabilities.ServerSendsInvitations)
        {
            return [];
        }

        try
        {
            return PlanFor(input);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException or OverflowException)
        {
            // 原文的值無法讀取：不寄，寫入照樣確認
            return [];
        }
    }

    private List<CalendarInvitationPlan> PlanFor(CalendarInvitationInput input)
    {
        var context = new CalendarEditContext(input.MyAddresses, null, _time.GetUtcNow(), CalendarWritable: true);
        EditableResource? before = Load(input.Before, input.Uid, context);
        EditableResource? after = Load(input.After, input.Uid, context);
        if (!IAmOrganizer(after ?? before, input.MyAddresses))
        {
            return [];
        }

        List<CalendarInvitationPlan> plans = [];
        switch (input.Kind)
        {
            case CalendarWriteKind.Create:
                Add(plans, after is null ? null : Whole(after, InvitationSubject.Request, input.MyAddresses));
                break;
            case CalendarWriteKind.Split:
                // 截止本身不在改變的欄位之中，所以分割不以改變的欄位判斷：剩下的部分是新的事件，原系列的規則一定改變
                Add(plans, after is null ? null : Whole(after, before is null ? InvitationSubject.Request : InvitationSubject.Update, input.MyAddresses));
                break;
            case CalendarWriteKind.Delete:
                PlanDelete(plans, input, before, after);
                break;
            case CalendarWriteKind.Edit:
            case CalendarWriteKind.Restore:
                PlanChange(plans, input, before, after);
                break;
            default:
                break;
        }

        return plans;
    }

    private void PlanDelete(List<CalendarInvitationPlan> plans, CalendarInvitationInput input, EditableResource? before, EditableResource? after)
    {
        if (before is null)
        {
            return;
        }

        if (after is null)
        {
            Add(plans, CancelWhole(before, input.MyAddresses));
            return;
        }

        if (input.Scope == CalendarEditScope.ThisOccurrence && input.Occurrence is { } occurrence)
        {
            Add(plans, CancelOccurrence(before, after, occurrence, input.MyAddresses));
            return;
        }

        // 這一次及之後：寄截止之後的系列
        Add(plans, Whole(after, InvitationSubject.Update, input.MyAddresses));
    }

    private void PlanChange(List<CalendarInvitationPlan> plans, CalendarInvitationInput input, EditableResource? before, EditableResource? after)
    {
        if (after is null)
        {
            if (before is not null)
            {
                Add(plans, CancelWhole(before, input.MyAddresses));
            }

            return;
        }

        if (before is null)
        {
            Add(plans, Whole(after, InvitationSubject.Request, input.MyAddresses));
            return;
        }

        if (!input.ChangedFields.Any(FieldComparison.IsVisible))
        {
            return;
        }

        if (input.Kind == CalendarWriteKind.Edit
            && input.Scope == CalendarEditScope.ThisOccurrence
            && input.Occurrence is { } occurrence
            && after.ExceptionAt(occurrence) is { } exception)
        {
            EventComponent previous = before.ExceptionAt(occurrence) ?? before.Master ?? exception;
            Add(plans, Only(after, exception, input.MyAddresses));
            Add(plans, CancelRemoved(after, exception, [previous], input.MyAddresses));
            return;
        }

        Add(plans, Whole(after, InvitationSubject.Update, input.MyAddresses));
        if (after.Master is { } master)
        {
            Add(plans, CancelRemoved(after, master, [before.Master, .. before.Exceptions], input.MyAddresses));
        }
    }

    /// <summary>整個事件（這個 <c>UID</c> 的所有元件）的 <c>REQUEST</c>，寄給所有元件的來賓。</summary>
    private CalendarInvitationPlan? Whole(EditableResource resource, InvitationSubject subject, IReadOnlyList<string> mine)
    {
        List<EventComponent> components = Components(resource);
        EventComponent main = components[0];
        List<string> recipients = Recipients(components, mine);
        return recipients.Count == 0
            ? null
            : Request(resource, components, recipients, Describe(resource, main, subject, lead: null));
    }

    /// <summary>只含一個例外的 <c>REQUEST</c>，寄給那個例外的來賓。</summary>
    private CalendarInvitationPlan? Only(EditableResource resource, EventComponent exception, IReadOnlyList<string> mine)
    {
        List<string> recipients = Recipients([exception], mine);
        return recipients.Count == 0
            ? null
            : Request(resource, [exception], recipients, Describe(resource, exception, InvitationSubject.Update, lead: null));
    }

    private static CalendarInvitationPlan? Request(EditableResource resource, IReadOnlyList<EventComponent> components, IReadOnlyList<string> recipients, (string Subject, string Summary) text) =>
        Detach(resource, components.Select(component => component.Block)) is { } detached
            ? new CalendarInvitationPlan(CalendarInvitationMethod.Request, recipients, ItipCalendar.Compose(detached.Document, detached.Blocks, "REQUEST"), text.Subject, text.Summary)
            : null;

    /// <summary>
    /// 刪除整個事件：以寫入之前的內容寄 <c>CANCEL</c> 給所有來賓，每個元件的序號加一、狀態是已取消、時間戳記是現在。
    /// </summary>
    private CalendarInvitationPlan? CancelWhole(EditableResource before, IReadOnlyList<string> mine)
    {
        List<EventComponent> components = Components(before);
        List<string> recipients = Recipients(components, mine);
        if (recipients.Count == 0)
        {
            return null;
        }

        (string subject, string summary) = Describe(before, components[0], InvitationSubject.Cancel, Text.Get("Cancelled"));
        if (Detach(before, components.Select(component => component.Block)) is not { } detached)
        {
            return null;
        }

        string stamp = IcalValues.Stamp(_time.GetUtcNow());
        foreach (IcalBlock block in detached.Blocks)
        {
            ItipCalendar.Set(block, "SEQUENCE", (new EventComponent(block).Sequence + 1).ToString(CultureInfo.InvariantCulture));
            ItipCalendar.Set(block, "DTSTAMP", stamp);
            ItipCalendar.Set(block, "STATUS", "CANCELLED");
        }

        return new CalendarInvitationPlan(CalendarInvitationMethod.Cancel, recipients, ItipCalendar.Compose(detached.Document, detached.Blocks, "CANCEL"), subject, summary);
    }

    /// <summary>
    /// 刪除某一次：帶那一次的 <c>RECURRENCE-ID</c> 的 <c>CANCEL</c>，寄給那一次的來賓。那一次有例外時以它為基礎，否則以系列為基礎
    /// （去掉重複的規則與日期，開始與 <c>RECURRENCE-ID</c> 寫成那一次、系列開始的形式）；序號與時間戳記取寫入之後的系列。
    /// </summary>
    private CalendarInvitationPlan? CancelOccurrence(EditableResource before, EditableResource after, CalendarTime occurrence, IReadOnlyList<string> mine)
    {
        if (before.Master is not { } master || before.MasterTimes is not { } series)
        {
            return null;
        }

        EventComponent? exception = before.ExceptionAt(occurrence);
        if (Detach(before, [(exception ?? master).Block]) is not { Blocks: [{ } source] } detached)
        {
            return null;
        }

        IcalBlock block = source;
        CalendarTime start;
        CalendarTime? end;
        if (exception is not null)
        {
            ComponentTimes own = before.Times[exception.Block];
            (start, end) = (own.Start, own.End);
        }
        else
        {
            ItipCalendar.Remove(block, "RRULE", "RDATE", "EXDATE", "EXRULE", "RECURRENCE-ID", "DTEND", "DURATION");
            (IReadOnlyList<string> parameters, string value) = series.Form.Format(series.Form.Wall(occurrence, TimeOnly.FromDateTime(series.StartWall)));
            Replace(block, IcalLine.Compose(["DTSTART", .. parameters], value));
            block.Items.Insert(block.Items.FindIndex(item => item is IcalLine line && line.Is("DTSTART")) + 1, IcalLine.Compose(["RECURRENCE-ID", .. parameters], value));
            (start, end) = (occurrence, null);
        }

        var component = new EventComponent(block);
        List<string> recipients = Recipients([component], mine);
        if (recipients.Count == 0)
        {
            return null;
        }

        EventComponent current = after.Master ?? new EventComponent(master.Block);
        ItipCalendar.Set(block, "SEQUENCE", current.Sequence.ToString(CultureInfo.InvariantCulture));
        if (current.First("DTSTAMP")?.Value is { } stamp)
        {
            ItipCalendar.Set(block, "DTSTAMP", stamp.Trim());
        }

        ItipCalendar.Set(block, "STATUS", "CANCELLED");
        string title = EventReader.Summary(component);
        return new CalendarInvitationPlan(
            CalendarInvitationMethod.Cancel,
            recipients,
            ItipCalendar.Compose(detached.Document, [block], "CANCEL"),
            Text.Subject(InvitationSubject.Cancel, title),
            Text.Summary(Text.Get("Cancelled"), start, end, EventReader.Location(component), EventReader.Description(component)));
    }

    /// <summary>
    /// 被移除的來賓：寫入之後的元件（<paramref name="target"/>：系列或那一次的例外）的複本，只留下被移除的人、狀態是已取消，
    /// 寄給被移除的人。被移除的人是之前的元件中有、而寫入之後的元件中沒有的來賓。
    /// </summary>
    private CalendarInvitationPlan? CancelRemoved(EditableResource after, EventComponent target, IEnumerable<EventComponent?> previous, IReadOnlyList<string> mine)
    {
        List<EventComponent> earlier = [.. previous.OfType<EventComponent>()];
        var now = new HashSet<string>(Recipients([target], mine).Select(AddressEquivalence.Normalize), StringComparer.Ordinal);
        List<string> removed = [.. Recipients(earlier, mine).Where(address => !now.Contains(AddressEquivalence.Normalize(address)))];
        if (removed.Count == 0)
        {
            return null;
        }

        if (Detach(after, [target.Block]) is not { Blocks: [{ } block] } detached)
        {
            return null;
        }

        var keep = new HashSet<string>(removed.Select(AddressEquivalence.Normalize), StringComparer.Ordinal);
        ItipCalendar.KeepAttendees(block, keep, earlier.SelectMany(component => component.All("ATTENDEE")));
        ItipCalendar.Set(block, "STATUS", "CANCELLED");
        (string subject, string summary) = Describe(after, target, InvitationSubject.Cancel, Text.Get("Cancelled"));
        return new CalendarInvitationPlan(CalendarInvitationMethod.Cancel, removed, ItipCalendar.Compose(detached.Document, [block], "CANCEL"), subject, summary);
    }

    private (string Subject, string Summary) Describe(EditableResource resource, EventComponent component, InvitationSubject subject, string? lead)
    {
        ComponentTimes times = resource.Times[component.Block];
        return (
            Text.Subject(subject, EventReader.Summary(component)),
            Text.Summary(lead, times.Start, times.End, EventReader.Location(component), EventReader.Description(component)));
    }

    /// <summary>這個 <c>UID</c> 的元件：系列在前，例外依原文的順序。</summary>
    private static List<EventComponent> Components(EditableResource resource) =>
        [.. new[] { resource.Master }.OfType<EventComponent>(), .. resource.Exceptions];

    /// <summary>元件的來賓位址：<c>mailto:</c> 的與會者，不含我與主辦人；同一個位址只列第一次，依原文的順序。</summary>
    private static List<string> Recipients(IEnumerable<EventComponent> components, IReadOnlyList<string> mine)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> recipients = [];
        foreach (EventComponent component in components)
        {
            string organizer = EventGuests.OrganizerAddress(component);
            foreach (AttendeeLine attendee in EventGuests.Attendees(component))
            {
                if (attendee.Address.Length == 0
                    || (organizer.Length > 0 && AddressEquivalence.AreEquivalent(attendee.Address, organizer))
                    || EventGuests.IsMe(attendee.Line.Value, mine)
                    || !seen.Add(AddressEquivalence.Normalize(attendee.Address)))
                {
                    continue;
                }

                recipients.Add(attendee.Address);
            }
        }

        return recipients;
    }

    /// <summary>我是主辦人：事件（系列，只有例外時是第一個）有 <c>ORGANIZER</c> 而且是我。沒有主辦人的個人事件沒有人要通知。</summary>
    private static bool IAmOrganizer(EditableResource? resource, IReadOnlyList<string> mine) =>
        resource is not null
        && (resource.Master ?? resource.Exceptions.FirstOrDefault())?.First("ORGANIZER")?.Value is { } organizer
        && EventGuests.IsMe(organizer, mine);

    private static EditableResource? Load(string? text, string uid, CalendarEditContext context) =>
        text is null ? null : EditableResource.Load(text, uid, context).Resource;

    /// <summary>
    /// 原文的另一份複本與其中對應的元件：每一封邀請在自己的複本上組成，彼此不影響，讀取的原文也不被修改。
    /// </summary>
    private static (IcalDocument Document, List<IcalBlock> Blocks)? Detach(EditableResource resource, IEnumerable<IcalBlock> blocks)
    {
        if (IcalDocument.Parse(resource.Document.ToText()) is not { } copy)
        {
            return null;
        }

        List<IcalBlock> mapped = [];
        foreach (IcalBlock block in blocks)
        {
            int index = resource.Root.Items.IndexOf(block);
            if (index < 0 || copy.Root.Items[index] is not IcalBlock found)
            {
                return null;
            }

            mapped.Add(found);
        }

        return (copy, mapped);
    }

    private static void Add(List<CalendarInvitationPlan> plans, CalendarInvitationPlan? plan)
    {
        if (plan is not null)
        {
            plans.Add(plan);
        }
    }

    private static void Replace(IcalBlock block, IcalLine line)
    {
        int index = block.Items.FindIndex(item => item is IcalLine existing && existing.Is(line.Name));
        if (index >= 0)
        {
            block.Items[index] = line;
        }
        else
        {
            block.Items.Insert(BlockChanges.PropertyEnd(block), line);
        }
    }
}
