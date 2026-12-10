using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Tests.Calendar.Editing;
using MailDesk.Infrastructure.Tests.Calendar.Reminders;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Invitations;

/// <summary>
/// 規劃者的表格：以編輯引擎實際寫入的前後原文決定方法、收件者與內容。伺服器代寄、不是主辦人、沒有其他與會者、只改提醒或顯示為時不寄；
/// 建立、修改、新增與移除來賓、只有這一次、分割、刪除整個事件、某一次與之後、復原各自對應的邀請。
/// </summary>
public sealed class CalendarInvitationPlannerTests
{
    private const string Bob = "bob@example.net";
    private const string Carol = "carol@example.org";

    private static readonly CalendarCapabilities ClientSends = CalendarCapabilities.Unknown(canWrite: true);

    private static readonly CalendarFieldKind[] AllFields = Enum.GetValues<CalendarFieldKind>();

    private static readonly CalendarCapabilities ServerSends = ClientSends with { ServerSendsInvitations = true };

    private readonly CalendarInvitationPlanner _planner = new(new ReminderClock(Now, TimeZoneInfo.Utc), CultureInfo.GetCultureInfo("en"));

    /// <summary>不重複的會議：我是主辦人，來賓是 Bob 與 Carol，另有一個提醒與一位會議室。</summary>
    private static string Meeting(params string[] extra) => Text(
    [
        .. Event(
            "meeting@example.org",
            [
                "SEQUENCE:0",
                "DTSTART;TZID=Asia/Taipei:20261215T140000",
                "DTEND;TZID=Asia/Taipei:20261215T150000",
                "SUMMARY:Review",
                "LOCATION:Room 7",
                "ORGANIZER;CN=Me:mailto:me@example.com",
                "ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:me@example.com",
                "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:" + Bob,
                "ATTENDEE;CN=Carol;PARTSTAT=NEEDS-ACTION:mailto:" + Carol,
                "ATTENDEE;CUTYPE=ROOM:urn:x-uid:room-7",
                .. extra,
                "BEGIN:VALARM",
                "ACTION:DISPLAY",
                "DESCRIPTION:Reminder",
                "TRIGGER:-PT10M",
                "END:VALARM",
            ]),
    ]);

    [Fact]
    public void Nothing_is_planned_when_the_server_sends_the_invitations()
    {
        string text = Meeting();

        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Create, null, text, AllFields, uid: "meeting@example.org", capabilities: ServerSends)));
    }

    [Fact]
    public void Nothing_is_planned_when_i_am_not_the_organizer_or_there_are_no_other_attendees()
    {
        string theirs = Meeting().Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER:mailto:boss@example.org", StringComparison.Ordinal);
        string personal = EditingSamples.Single();
        string alone = Text([.. Event("alone@example.org", "DTSTART:20261215T060000Z", "ORGANIZER:mailto:me@example.com", "ATTENDEE:mailto:me@example.com")]);

        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Create, null, theirs, AllFields, uid: "meeting@example.org")));
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Create, null, personal, AllFields, uid: "single@example.org")));
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Create, null, alone, AllFields, uid: "alone@example.org")));

        // 來賓的副本：刪除與復原（重新加入被移除的事件）都不寄
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Delete, theirs, null, [], uid: "meeting@example.org", scope: CalendarEditScope.AllOccurrences)));
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Restore, null, theirs, AllFields, uid: "meeting@example.org")));
    }

    [Fact]
    public void Creating_a_meeting_sends_a_request_with_the_method_and_without_the_alarms_to_every_guest()
    {
        string text = Meeting();

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Create, null, text, AllFields, uid: "meeting@example.org")));

        Assert.Equal(CalendarInvitationMethod.Request, plan.Method);
        Assert.Equal([Bob, Carol], plan.Recipients);
        Assert.Equal("Invitation: Review", plan.Subject);
        Assert.Contains("Where: Room 7", plan.Summary, StringComparison.Ordinal);
        Assert.Contains("\r\nMETHOD:REQUEST\r\n", plan.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("VALARM", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("ATTENDEE;CUTYPE=ROOM:urn:x-uid:room-7", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("PRODID:-//MailDesk//MailDesk//EN", plan.CalendarText, StringComparison.Ordinal);
        Readable(plan.CalendarText);
    }

    [Theory]
    [InlineData(nameof(CalendarFieldKind.Alarms))]
    [InlineData(nameof(CalendarFieldKind.Transparency))]
    public void Changing_only_alarms_or_show_as_sends_nothing(string field)
    {
        string text = Meeting();
        var kind = Enum.Parse<CalendarFieldKind>(field);

        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Edit, text, text, [kind], uid: "meeting@example.org", scope: CalendarEditScope.AllOccurrences)));
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Edit, text, text, [CalendarFieldKind.Alarms, CalendarFieldKind.Transparency], uid: "meeting@example.org", scope: CalendarEditScope.AllOccurrences)));
    }

    [Fact]
    public void Changing_visible_content_of_all_occurrences_sends_an_updated_request_of_the_whole_event()
    {
        string before = EditingSamples.Weekly();
        (CalendarApplyResult result, _) = Edit(before, EditingSamples.WeeklyUid, At("2026-10-26T13:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Location = "Room 9" });

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Edit, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.AllOccurrences, At("2026-10-26T13:00:00Z"))));

        Assert.Equal((CalendarInvitationMethod.Request, "Updated invitation: Weekly sync with a summary that is long enough to have been folded by the server"), (plan.Method, plan.Subject));
        Assert.Equal([Bob], plan.Recipients);
        Assert.Equal(3, Count(plan.CalendarText, "BEGIN:VEVENT"));
        Assert.DoesNotContain("UID:other@example.org", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VTIMEZONE", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:3", plan.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Changing_this_occurrence_sends_a_request_that_contains_only_that_exception()
    {
        string before = EditingSamples.Weekly();
        CalendarTime occurrence = At("2026-10-26T13:00:00Z");
        (CalendarApplyResult result, _) = Edit(before, EditingSamples.WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Special" });

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Edit, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.ThisOccurrence, occurrence)));

        Assert.Equal(CalendarInvitationMethod.Request, plan.Method);
        Assert.Equal(1, Count(plan.CalendarText, "BEGIN:VEVENT"));
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261026T090000", plan.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("RRULE:FREQ=WEEKLY", plan.CalendarText, StringComparison.Ordinal);
        Assert.Equal("Updated invitation: Special", plan.Subject);
    }

    [Fact]
    public void Adding_a_guest_sends_the_request_to_every_guest_including_the_new_one()
    {
        string before = Meeting();
        (CalendarApplyResult result, _) = Edit(before, "meeting@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Guests = [.. fields.Guests, new CalendarAttendee(new MailDesk.Core.Invites.InvitePerson("Dan", "dan@example.com"), CalendarAttendeeRole.Required, MailDesk.Core.Invites.InviteParticipation.NeedsAction)],
        });

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Edit, before, result.Text, result.ChangedFields, "meeting@example.org", CalendarEditScope.AllOccurrences)));

        Assert.Equal([Bob, Carol, "dan@example.com"], plan.Recipients);
    }

    [Fact]
    public void Removing_a_guest_cancels_for_that_guest_and_updates_the_others()
    {
        string before = Meeting();
        (CalendarApplyResult result, _) = Edit(before, "meeting@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Guests = [.. fields.Guests.Where(guest => guest.Person.Address != Carol)],
        });

        IReadOnlyList<CalendarInvitationPlan> plans = _planner.Plan(Input(CalendarWriteKind.Edit, before, result.Text, result.ChangedFields, "meeting@example.org", CalendarEditScope.AllOccurrences));

        Assert.Equal([CalendarInvitationMethod.Request, CalendarInvitationMethod.Cancel], plans.Select(plan => plan.Method));
        Assert.Equal([Bob], plans[0].Recipients);
        CalendarInvitationPlan cancel = plans[1];
        Assert.Equal([Carol], cancel.Recipients);
        Assert.Equal("Canceled: Review", cancel.Subject);
        Assert.Contains("\r\nMETHOD:CANCEL\r\n", cancel.CalendarText, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED", cancel.CalendarText, StringComparison.Ordinal);
        Assert.Contains("mailto:" + Carol, cancel.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("mailto:" + Bob, cancel.CalendarText, StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:1", cancel.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("STATUS:CANCELLED", plans[0].CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_the_whole_event_cancels_it_for_every_guest_with_a_higher_sequence()
    {
        string before = Meeting();

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Delete, before, null, [], "meeting@example.org", CalendarEditScope.AllOccurrences)));

        Assert.Equal((CalendarInvitationMethod.Cancel, "Canceled: Review"), (plan.Method, plan.Subject));
        Assert.Equal([Bob, Carol], plan.Recipients);
        Assert.Contains("SEQUENCE:1", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("DTSTAMP:" + NowStamp, plan.CalendarText, StringComparison.Ordinal);
        Assert.StartsWith("This event has been canceled.", plan.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_the_event_from_a_resource_that_keeps_other_events_cancels_it()
    {
        string before = EditingSamples.Weekly();
        CalendarApplyResult result = CalendarEventEditor.Delete(before, EditingSamples.WeeklyUid, At("2026-10-05T13:00:00Z"), CalendarEditScope.AllOccurrences, Read(before, EditingSamples.WeeklyUid, At("2026-10-05T13:00:00Z")).Fields, Context());
        Assert.Contains("UID:other@example.org", result.Text, StringComparison.Ordinal);

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Delete, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.AllOccurrences, At("2026-10-05T13:00:00Z"))));

        Assert.Equal(CalendarInvitationMethod.Cancel, plan.Method);
        Assert.Equal(3, Count(plan.CalendarText, "BEGIN:VEVENT"));
        Assert.Contains("SEQUENCE:3", plan.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_one_occurrence_cancels_that_occurrence_by_its_recurrence_id()
    {
        string before = EditingSamples.Weekly();
        CalendarTime occurrence = At("2026-10-26T13:00:00Z");
        CalendarApplyResult result = CalendarEventEditor.Delete(before, EditingSamples.WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, Read(before, EditingSamples.WeeklyUid, occurrence).Fields, Context());

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Delete, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.ThisOccurrence, occurrence)));

        Assert.Equal(CalendarInvitationMethod.Cancel, plan.Method);
        Assert.Equal([Bob], plan.Recipients);
        Assert.Equal(1, Count(plan.CalendarText, "BEGIN:VEVENT"));
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261026T090000", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("DTSTART;TZID=America/New_York:20261026T090000", plan.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("RRULE:FREQ=WEEKLY", plan.CalendarText, StringComparison.Ordinal);
        Assert.DoesNotContain("EXDATE", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:3", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED", plan.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_an_occurrence_that_has_an_exception_cancels_the_exception()
    {
        string before = EditingSamples.Weekly();
        CalendarTime occurrence = At("2026-11-02T14:00:00Z");
        CalendarApplyResult result = CalendarEventEditor.Delete(before, EditingSamples.WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, Read(before, EditingSamples.WeeklyUid, occurrence).Fields, Context());

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Delete, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.ThisOccurrence, occurrence)));

        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261102T090000", plan.CalendarText, StringComparison.Ordinal);
        Assert.Contains("LOCATION:Room 2", plan.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_this_and_following_sends_the_truncated_series_as_an_update()
    {
        string before = EditingSamples.Weekly();
        CalendarTime occurrence = At("2026-11-09T14:00:00Z");
        CalendarApplyResult result = CalendarEventEditor.Delete(before, EditingSamples.WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing, Read(before, EditingSamples.WeeklyUid, occurrence).Fields, Context());

        CalendarInvitationPlan plan = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Delete, before, result.Text, result.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.ThisAndFollowing, occurrence)));

        Assert.Equal(CalendarInvitationMethod.Request, plan.Method);
        Assert.StartsWith("Updated invitation:", plan.Subject, StringComparison.Ordinal);
        Assert.Contains("UNTIL=", plan.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_split_sends_a_request_for_the_remainder_and_an_update_for_the_truncated_series()
    {
        string before = EditingSamples.Weekly();
        CalendarTime occurrence = At("2026-11-09T14:00:00Z");
        CalendarEventSnapshot snapshot = Read(before, EditingSamples.WeeklyUid, occurrence);
        var update = new CalendarEventUpdate(EditingSamples.WeeklyUid, occurrence, CalendarEditScope.ThisAndFollowing, snapshot.Fields, snapshot.Fields with { Alarms = [] }, snapshot.SeriesStart);
        CalendarSplitResult split = CalendarEventEditor.Split(before, update, "remainder@example.org", Context());
        Assert.Equal(CalendarApplyStatus.Applied, split.Status);

        IReadOnlyList<CalendarInvitationPlan> remainder = _planner.Plan(Input(CalendarWriteKind.Split, null, split.Remainder, split.ChangedFields, "remainder@example.org", CalendarEditScope.ThisAndFollowing, occurrence));
        IReadOnlyList<CalendarInvitationPlan> original = _planner.Plan(Input(CalendarWriteKind.Split, before, split.Original, split.ChangedFields, EditingSamples.WeeklyUid, CalendarEditScope.ThisAndFollowing, occurrence));

        CalendarInvitationPlan first = Assert.Single(remainder);
        Assert.Equal(CalendarInvitationMethod.Request, first.Method);
        Assert.Equal([Bob], first.Recipients);
        Assert.StartsWith("Invitation:", first.Subject, StringComparison.Ordinal);
        Assert.Contains("UID:remainder@example.org", first.CalendarText, StringComparison.Ordinal);
        CalendarInvitationPlan second = Assert.Single(original);
        Assert.StartsWith("Updated invitation:", second.Subject, StringComparison.Ordinal);
        Assert.Contains("UID:" + EditingSamples.WeeklyUid, second.CalendarText, StringComparison.Ordinal);
    }

    [Fact]
    public void Restoring_a_deleted_meeting_sends_it_again_and_restoring_a_created_one_cancels_it()
    {
        string text = Meeting();

        CalendarInvitationPlan again = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Restore, null, text, AllFields, "meeting@example.org")));
        CalendarInvitationPlan gone = Assert.Single(_planner.Plan(Input(CalendarWriteKind.Restore, text, null, AllFields, "meeting@example.org")));

        Assert.Equal(CalendarInvitationMethod.Request, again.Method);
        Assert.Equal(CalendarInvitationMethod.Cancel, gone.Method);
        Assert.Equal([Bob, Carol], gone.Recipients);
    }

    [Fact]
    public void Content_that_cannot_be_read_plans_nothing()
    {
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Create, null, "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\n", AllFields, "meeting@example.org")));
        Assert.Empty(_planner.Plan(Input(CalendarWriteKind.Edit, "garbage", "garbage", [CalendarFieldKind.Summary], "meeting@example.org")));
    }

    [Fact]
    public void The_same_write_plans_the_same_invitations()
    {
        string before = Meeting();
        (CalendarApplyResult result, _) = Edit(before, "meeting@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with { Summary = "Review 2" });
        CalendarInvitationInput input = Input(CalendarWriteKind.Edit, before, result.Text, result.ChangedFields, "meeting@example.org", CalendarEditScope.AllOccurrences);

        CalendarInvitationPlan first = Assert.Single(_planner.Plan(input));
        CalendarInvitationPlan second = Assert.Single(_planner.Plan(input));

        Assert.Equal(first.CalendarText, second.CalendarText);
        Assert.Equal(first.Summary, second.Summary);
    }

    private static CalendarInvitationInput Input(
        CalendarWriteKind kind,
        string? before,
        string? after,
        IReadOnlyList<CalendarFieldKind> changed,
        string uid,
        CalendarEditScope? scope = null,
        CalendarTime? occurrence = null,
        CalendarCapabilities? capabilities = null) =>
        new(new AccountId(1), new CalendarId(1), capabilities ?? ClientSends, Me, kind, before, after, changed, scope, occurrence, uid);

    private static int Count(string text, string line) => text.Split("\r\n").Count(item => item == line);
}
