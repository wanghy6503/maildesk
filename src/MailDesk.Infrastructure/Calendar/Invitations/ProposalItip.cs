using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Writes;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>
/// 提議新時間（<c>COUNTER</c>）與拒絕提議（<c>DECLINECOUNTER</c>）的 iTIP 內容，以事件的原文逐行組成：只留下那個事件的元件，
/// 提議只有我的與會者（回覆狀態是暫定）、新的開始與結束與說明，寄給主辦人；拒絕寄給提議的人。
/// </summary>
internal sealed class ProposalItip(InvitationText text, TimeProvider time)
{
    /// <summary>
    /// 提議新時間。<paramref name="occurrence"/> 有值而事件是重複的時，只針對那一次（帶 <c>RECURRENCE-ID</c>、去掉重複的規則）；
    /// 沒有值時針對整個事件。
    /// </summary>
    public (CalendarInvitationPlan? Plan, CalendarProposalOutcome Outcome) Counter(string source, string uid, CalendarTime? occurrence, IReadOnlyList<string> mine, CalendarProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.Start.Kind != proposal.End.Kind || !Before(proposal.Start, proposal.End))
        {
            return (null, CalendarProposalOutcome.InvalidTime);
        }

        var context = new CalendarEditContext(mine, null, time.GetUtcNow(), CalendarWritable: true);
        if (EditableResource.Load(source, uid, context).Resource is not { } resource)
        {
            return (null, CalendarProposalOutcome.EventNotFound);
        }

        EventComponent main = resource.Master ?? resource.Exceptions[0];
        string organizer = EventGuests.OrganizerAddress(main);
        if (organizer.Length == 0)
        {
            return (null, CalendarProposalOutcome.NoRecipient);
        }

        EventComponent? exception = occurrence is { } wanted ? resource.ExceptionAt(wanted) : null;
        bool single = occurrence is not null && exception is null && resource.IsRecurring;
        EventComponent basis = exception ?? (occurrence is null ? main : resource.Master ?? main);
        if (EventGuests.IsMe(EventGuests.OrganizerAddress(basis), mine)
            || EventGuests.Attendees(basis).FirstOrDefault(attendee => EventGuests.IsMe(attendee.Line.Value, mine)) is not { } me)
        {
            return (null, CalendarProposalOutcome.NotAllowed);
        }

        if (IcalDocument.Parse(resource.Document.ToText()) is not { } copy
            || copy.Root.Items[resource.Root.Items.IndexOf(basis.Block)] is not IcalBlock block)
        {
            return (null, CalendarProposalOutcome.EventNotFound);
        }

        if (single && resource.MasterTimes is { } series)
        {
            ItipCalendar.Remove(block, "RRULE", "RDATE", "EXDATE", "EXRULE", "RECURRENCE-ID");
            (IReadOnlyList<string> parameters, string value) = series.Form.Format(series.Form.Wall(occurrence!.Value, TimeOnly.FromDateTime(series.StartWall)));
            int uidLine = block.Items.FindIndex(item => item is IcalLine line && line.Is("UID"));
            block.Items.Insert(uidLine + 1, IcalLine.Compose(["RECURRENCE-ID", .. parameters], value));
        }

        ItipCalendar.Remove(block, "ATTENDEE", "DTSTART", "DTEND", "DURATION", "COMMENT");
        block.Items.Insert(BlockChanges.PropertyEnd(block), Tentative(me.Line));
        SetTime(block, "DTEND", proposal.End);
        SetTime(block, "DTSTART", proposal.Start);
        ItipCalendar.Set(block, "DTSTAMP", IcalValues.Stamp(time.GetUtcNow()));
        if (proposal.Comment.Trim() is { Length: > 0 } comment)
        {
            block.Items.Insert(BlockChanges.PropertyEnd(block), IcalLine.Compose(["COMMENT"], IcalValues.Escape(comment)));
        }

        var component = new EventComponent(block);
        string title = EventReader.Summary(component);
        return (
            new CalendarInvitationPlan(
                CalendarInvitationMethod.Counter,
                [organizer],
                ItipCalendar.Compose(copy, [block], "COUNTER"),
                text.Subject(InvitationSubject.Counter, title),
                text.Summary(text.Get("Counter"), proposal.Start, proposal.End, EventReader.Location(component), string.Empty, proposal.Comment)),
            CalendarProposalOutcome.Queued);
    }

    /// <summary>拒絕收到的提議：提議的內容（我是主辦人）去掉說明、時間戳記是現在，寄給提議的人。</summary>
    public (CalendarInvitationPlan? Plan, CalendarProposalOutcome Outcome) DeclineCounter(string counter, IReadOnlyList<string> mine)
    {
        var context = new CalendarEditContext(mine, null, time.GetUtcNow(), CalendarWritable: true);
        if (IcalDocument.Parse(counter) is not { } parsed
            || parsed.Root.Blocks.FirstOrDefault(block => block.Is("VEVENT")) is not { } first
            || new EventComponent(first).Uid is not { } uid
            || EditableResource.Load(counter, uid, context).Resource is not { } resource)
        {
            return (null, CalendarProposalOutcome.EventNotFound);
        }

        EventComponent main = resource.Master ?? resource.Exceptions[0];
        if (!EventGuests.IsMe(EventGuests.OrganizerAddress(main), mine))
        {
            return (null, CalendarProposalOutcome.NotAllowed);
        }

        if (EventGuests.Attendees(main).FirstOrDefault(attendee => attendee.Address.Length > 0 && !EventGuests.IsMe(attendee.Line.Value, mine)) is not { } proposer)
        {
            return (null, CalendarProposalOutcome.NoRecipient);
        }

        if (IcalDocument.Parse(resource.Document.ToText()) is not { } copy
            || copy.Root.Items[resource.Root.Items.IndexOf(main.Block)] is not IcalBlock block)
        {
            return (null, CalendarProposalOutcome.EventNotFound);
        }

        ItipCalendar.Remove(block, "COMMENT");
        ItipCalendar.Set(block, "DTSTAMP", IcalValues.Stamp(time.GetUtcNow()));
        ComponentTimes times = resource.Times[main.Block];
        string title = EventReader.Summary(main);
        return (
            new CalendarInvitationPlan(
                CalendarInvitationMethod.DeclineCounter,
                [proposer.Address],
                ItipCalendar.Compose(copy, [block], "DECLINECOUNTER"),
                text.Subject(InvitationSubject.DeclineCounter, title),
                text.Summary(text.Get("DeclineCounter"), times.Start, times.End, EventReader.Location(main), string.Empty)),
            CalendarProposalOutcome.Queued);
    }

    /// <summary>我的與會者行，回覆狀態改為暫定（其他參數保留）。</summary>
    private static IcalLine Tentative(IcalLine attendee)
    {
        IEnumerable<string> parameters = attendee.Segments.Skip(1).Where(segment => !string.Equals(IcalLine.ParameterName(segment), "PARTSTAT", StringComparison.OrdinalIgnoreCase));
        return IcalLine.Compose([attendee.Segments[0], .. parameters, "PARTSTAT=TENTATIVE"], attendee.Value ?? string.Empty);
    }

    /// <summary>寫入時間：全天是日期，確切的時刻是 UTC，浮動是牆上時間；加在 <c>UID</c> 之後。</summary>
    private static void SetTime(IcalBlock block, string name, CalendarTime value)
    {
        IcalLine line = value.Kind switch
        {
            CalendarTimeKind.Date => IcalLine.Compose([name, "VALUE=DATE"], IcalValues.Date(value.Date!.Value)),
            CalendarTimeKind.Instant => IcalLine.Compose([name], IcalValues.Utc(value.Instant!.Value.UtcDateTime)),
            _ => IcalLine.Compose([name], IcalValues.Wall(value.Floating!.Value)),
        };
        int uid = block.Items.FindIndex(item => item is IcalLine existing && existing.Is("UID"));
        block.Items.Insert(uid >= 0 ? uid + 1 : BlockChanges.PropertyEnd(block), line);
    }

    private static bool Before(CalendarTime start, CalendarTime end) => start.Kind switch
    {
        CalendarTimeKind.Date => start.Date < end.Date,
        CalendarTimeKind.Instant => start.Instant < end.Instant,
        _ => start.Floating < end.Floating,
    };
}
