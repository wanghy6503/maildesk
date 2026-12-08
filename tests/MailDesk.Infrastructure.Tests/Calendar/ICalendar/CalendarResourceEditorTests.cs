using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Calendar.ICalendar;

/// <summary>
/// 原文的編輯：加入行事曆的新資源、整個系列或某一次的回覆狀態、新增的例外的 RECURRENCE-ID 與系列一致、
/// VTIMEZONE 的帶入與同名衝突、以邀請的版本取代，以及其他元件、VALARM、X- 屬性、SEQUENCE 與 DTSTAMP 不變。
/// </summary>
public sealed partial class CalendarResourceEditorTests
{
    private static readonly string[] Me = ["me@example.com"];

    private static readonly string[] People =
    [
        "ORGANIZER;CN=Organizer:mailto:organizer@example.org",
        "ATTENDEE;CN=Me;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE;X-NUM-GUESTS=0:mailto:me@example.com",
        "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:bob@example.net",
    ];

    /// <summary>自訂時區中每週一的系列（不含例外）。</summary>
    private static readonly string[] SeriesHead =
    [
        "X-WR-CALNAME:Work",
        .. CustomizedSouthern,
        "BEGIN:VEVENT",
        "UID:weekly@example.org",
        "DTSTAMP:20261201T010000Z",
        "SEQUENCE:2",
        "DTSTART;TZID=Customized Time Zone:20260706T090000",
        "DTEND;TZID=Customized Time Zone:20260706T100000",
        "RRULE:FREQ=WEEKLY;COUNT=10",
        "SUMMARY:Weekly sync",
        "X-MICROSOFT-CDO-BUSYSTATUS:BUSY",
        .. People,
        "BEGIN:VALARM",
        "ACTION:DISPLAY",
        "TRIGGER:-PT10M",
        "DESCRIPTION:Reminder",
        "X-APPLE-DEFAULT-ALARM:TRUE",
        "END:VALARM",
        "END:VEVENT",
    ];

    /// <summary>系列，加上一個移動過、我已拒絕的例外，和一個尚未回覆的例外。</summary>
    private static readonly string[] SeriesLines =
    [
        .. SeriesHead,
        .. Exception("20260713T090000", "20260713T140000", "Moved", "ATTENDEE;CN=Me;PARTSTAT=DECLINED:mailto:me@example.com"),
        .. Exception("20260720T090000", "20260720T090000", "Weekly sync", "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com"),
    ];

    private static readonly string Copy = Text(SeriesLines);

    [Fact]
    public void A_new_resource_drops_the_method_and_other_events_and_keeps_everything_else()
    {
        string invitation = Text(["METHOD:REQUEST", .. SeriesLines, .. Event("other@example.org", "DTSTART:20261210T010000Z"), "BEGIN:VTODO", "UID:todo@example.org", "SUMMARY:Task", "END:VTODO"]);

        CalendarEditResult result = CalendarResourceEditor.ForNewResource(invitation);

        IcalCalendar edited = Edited(result);
        Assert.Null(edited.Method);
        Assert.DoesNotContain("METHOD", result.Text!, StringComparison.Ordinal);
        Assert.Equal(["weekly@example.org"], edited.Events.Select(item => item.Uid).Distinct());
        Assert.Empty(edited.Todos);
        Assert.Equal(3, edited.Events.Count);
        Assert.Equal("Customized Time Zone", Assert.Single(edited.TimeZones).TzId);
        Assert.Contains("X-MICROSOFT-CDO-BUSYSTATUS:BUSY", result.Text, StringComparison.Ordinal);
        Assert.Contains("X-APPLE-DEFAULT-ALARM:TRUE", result.Text, StringComparison.Ordinal);
        Assert.All(edited.Events, item => Assert.Equal(2, item.Sequence));
    }

    [Fact]
    public void An_answer_to_the_whole_series_is_set_on_the_series_and_every_exception_including_their_own_answers()
    {
        string invitation = Text(["METHOD:REQUEST", .. SeriesHead]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, Me, InviteAnswer.Accepted);

        IcalCalendar edited = Edited(result);
        Assert.Equal(3, edited.Events.Count);
        Assert.All(edited.Events, item =>
        {
            Attendee mine = item.Attendees.Single(attendee => attendee.Value!.OriginalString.EndsWith("me@example.com", StringComparison.Ordinal));
            Assert.Equal("ACCEPTED", mine.ParticipationStatus);
            Assert.Null(mine.Parameters.Get("RSVP"));
            Assert.Equal("ACCEPTED", item.Attendees.Single(attendee => attendee.CommonName == "Bob").ParticipationStatus);
            Assert.Equal(2, item.Sequence);
            Assert.Equal(new DateTime(2026, 12, 1, 1, 0, 0), item.DtStamp!.Value);
        });
        Assert.Contains("X-NUM-GUESTS=0", result.Text!, StringComparison.Ordinal);
        Assert.Contains("X-APPLE-DEFAULT-ALARM:TRUE", result.Text, StringComparison.Ordinal);
        Assert.Contains("X-MICROSOFT-CDO-BUSYSTATUS:BUSY", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_to_one_occurrence_changes_only_that_exception()
    {
        // 邀請的 RECURRENCE-ID 以 UTC 表示；副本以自訂時區的牆上時間表示同一個時刻（7 月是 +10:00）
        string invitation = Text(["METHOD:REQUEST", .. Invited("RECURRENCE-ID:20260719T230000Z", "DTSTART:20260719T230000Z", "DTEND:20260720T000000Z")]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, Me, InviteAnswer.Tentative);

        List<string> before = Blocks(Copy);
        List<string> after = Blocks(result.Text!);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before[0], after[0]);
        Assert.Equal(before[1], after[1]);
        Assert.NotEqual(before[2], after[2]);
        Assert.Equal(Remainder(Copy), Remainder(result.Text!));
        Assert.Contains("X-WR-CALNAME:Work", result.Text!, StringComparison.Ordinal);
        Assert.Equal(Answers(Copy)[..2], Answers(result.Text!)[..2]);
        Assert.Equal(InviteParticipation.Tentative, Answers(result.Text!)[2]);
    }

    [Fact]
    public void An_answer_to_an_occurrence_the_copy_has_no_exception_for_adds_the_invitation_as_an_exception_in_the_series_form()
    {
        string invitation = Text(["METHOD:REQUEST", .. Invited("RECURRENCE-ID:20260726T230000Z", "DTSTART;TZID=Asia/Taipei:20260727T150000", "DTEND;TZID=Asia/Taipei:20260727T160000")]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, Me, InviteAnswer.Accepted);

        List<string> before = Blocks(Copy);
        List<string> after = Blocks(result.Text!);
        Assert.Equal(before, after[..3]);
        string added = Assert.Single(after[3..]);
        Assert.Contains("RECURRENCE-ID;TZID=Customized Time Zone:20260727T090000", added, StringComparison.Ordinal);
        Assert.Contains("DTSTART;TZID=Asia/Taipei:20260727T150000", added, StringComparison.Ordinal);
        Assert.Equal(InviteParticipation.Accepted, Answers(result.Text!)[3]);
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261207", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T000000", "RECURRENCE-ID;VALUE=DATE:20261214")]
    [InlineData("DTSTART:20261207T010000Z", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "RECURRENCE-ID:20261214T010000Z")]
    [InlineData("DTSTART;TZID=America/New_York:20261207T090000", "RECURRENCE-ID:20261214T140000Z", "RECURRENCE-ID;TZID=America/New_York:20261214T090000")]
    [InlineData("DTSTART:20261207T090000", "RECURRENCE-ID:20261214T090000", "RECURRENCE-ID:20261214T090000")]
    public void A_new_exception_takes_the_value_type_and_zone_of_the_series_start(string seriesStart, string invitedIdentifier, string expected)
    {
        string copy = Text(Event("weekly@example.org", [seriesStart, "RRULE:FREQ=WEEKLY", .. People]));
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", [invitedIdentifier, "DTSTART:20261214T060000Z", .. People])]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Contains(expected + "\r\n", Assert.Single(Blocks(result.Text!)[1..]), StringComparison.Ordinal);
    }

    [Fact]
    public void A_zone_the_copy_does_not_define_is_carried_over_with_the_new_exception()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "RRULE:FREQ=WEEKLY", .. People]));
        string invitation = Text(["METHOD:REQUEST", .. CustomizedSouthern, .. Event("weekly@example.org", ["RECURRENCE-ID;TZID=Asia/Taipei:20260713T090000", "DTSTART;TZID=Customized Time Zone:20260713T140000", .. People])]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Equal("Customized Time Zone", Assert.Single(Edited(result).TimeZones).TzId);
        CalendarEventComponent added = Parsed(result.Text!)[1];
        Assert.Equal(new DateTimeOffset(2026, 7, 13, 14, 0, 0, TimeSpan.FromHours(10)), added.Start.Instant);
    }

    [Fact]
    public void A_same_named_zone_defined_differently_and_still_used_by_the_copy_is_carried_under_another_name()
    {
        string[] fixedZone = ["BEGIN:VTIMEZONE", "TZID:Customized Time Zone", "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:+0530", "TZOFFSETTO:+0530", "END:STANDARD", "END:VTIMEZONE"];
        string invitation = Text(["METHOD:REQUEST", .. fixedZone, .. Invited("RECURRENCE-ID;TZID=Customized Time Zone:20260727T043000", "DTSTART;TZID=Customized Time Zone:20260727T100000", "DTEND;TZID=Customized Time Zone:20260727T110000")]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Equal(["Customized Time Zone", "Customized Time Zone 1"], Edited(result).TimeZones.Select(zone => zone.TzId).Order());
        List<CalendarEventComponent> components = Parsed(result.Text!);
        Assert.Equal(new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.FromHours(10)), components[0].Start.Instant);
        Assert.Equal(new DateTimeOffset(2026, 7, 27, 10, 0, 0, TimeSpan.FromHours(5.5)), components[3].Start.Instant);
        Assert.Equal("Customized Time Zone 1", components[3].TimeZone);
        Assert.Equal(new DateTimeOffset(2026, 7, 27, 9, 0, 0, TimeSpan.FromHours(10)), components[3].RecurrenceId!.Value.Instant);
    }

    [Fact]
    public void A_copy_where_none_of_my_identities_is_an_attendee_is_not_answered()
    {
        string invitation = Text(["METHOD:REQUEST", .. SeriesLines]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, ["someone@example.net"], InviteAnswer.Accepted);

        Assert.Equal(new CalendarEditResult(CalendarEditStatus.NotAnAttendee, null), result);
    }

    [Fact]
    public void My_identity_is_matched_in_its_equivalent_form()
    {
        string invitation = Text(["METHOD:REQUEST", .. SeriesLines]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(Copy, invitation, ["other@example.net", "Me+calendar@Example.com"], InviteAnswer.Declined);

        Assert.All(Answers(result.Text!), answer => Assert.Equal(InviteParticipation.Declined, answer));
    }

    [Fact]
    public void A_copy_of_another_event_or_an_unreadable_text_is_not_edited()
    {
        string other = Text(["METHOD:REQUEST", .. Event("other@example.org", ["DTSTART:20261210T010000Z", .. People])]);

        Assert.Equal(CalendarEditStatus.DifferentEvent, CalendarResourceEditor.SetMyAnswer(Copy, other, Me, InviteAnswer.Accepted).Status);
        Assert.Equal(CalendarEditStatus.DifferentEvent, CalendarResourceEditor.ReplaceWithInvitation(Copy, other).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.SetMyAnswer("not a calendar", other, Me, InviteAnswer.Accepted).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.SetMyAnswer(Copy, "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n", Me, InviteAnswer.Accepted).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.ForNewResource(string.Empty).Status);
    }

    [Fact]
    public void Replacing_the_whole_series_takes_every_component_of_the_invitation_and_its_zone()
    {
        string[] shifted = [.. CustomizedSouthern.Select(line => line.Replace("BYDAY=1SU;BYMONTH=10", "BYDAY=2SU;BYMONTH=10", StringComparison.Ordinal))];
        string invitation = Text(
        [
            "METHOD:REQUEST",
            .. shifted,
            .. Event("weekly@example.org", ["SEQUENCE:3", "DTSTART;TZID=Customized Time Zone:20260706T100000", "RRULE:FREQ=WEEKLY;COUNT=10", "SUMMARY:Weekly sync, later", .. People]),
        ]);

        CalendarEditResult result = CalendarResourceEditor.ReplaceWithInvitation(Copy, invitation);

        IcalCalendar edited = Edited(result);
        CalendarEvent series = Assert.Single(edited.Events);
        Assert.Equal(("Weekly sync, later", 3), (series.Summary, series.Sequence));
        Assert.Single(edited.TimeZones);

        // 帶入的是邀請的定義：日光節約時間從 10 月第二個星期日才開始，所以 10 月 4 日仍是 +10:00
        CalendarTime fourth = new CalendarTimeZoneResolver(edited).TimeOf(new CalDateTime(new DateOnly(2026, 10, 4), new TimeOnly(12, 0), "Customized Time Zone"));
        Assert.Equal(TimeSpan.FromHours(10), fourth.Instant!.Value.Offset);
        Assert.Null(edited.Method);
    }

    [Fact]
    public void Replacing_one_occurrence_swaps_that_exception_and_leaves_the_rest()
    {
        string invitation = Text(["METHOD:REQUEST", .. CustomizedSouthern, .. Invited("RECURRENCE-ID;TZID=Customized Time Zone:20260713T090000", "DTSTART;TZID=Customized Time Zone:20260713T160000", "DTEND;TZID=Customized Time Zone:20260713T170000", "SUMMARY:Moved again")]);

        CalendarEditResult result = CalendarResourceEditor.ReplaceWithInvitation(Copy, invitation);

        List<string> before = Blocks(Copy);
        List<string> after = Blocks(result.Text!);
        Assert.Equal([before[0], before[2]], after[..2]);
        Assert.Contains("SUMMARY:Moved again", Assert.Single(after[2..]), StringComparison.Ordinal);
        Assert.Equal(["Weekly sync", "Weekly sync", "Moved again"], Parsed(result.Text!).Select(component => component.Summary));
    }

    [Fact]
    public void Properties_the_copy_did_not_have_are_not_added()
    {
        string copy = Text(
        [
            .. Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "RRULE:FREQ=WEEKLY", .. People]),
            "BEGIN:VEVENT", "UID:weekly@example.org", "RECURRENCE-ID;TZID=Asia/Taipei:20260713T090000", "DTSTART;TZID=Asia/Taipei:20260713T140000", .. People, "END:VEVENT",
            "BEGIN:VTODO", "SUMMARY:Task without a uid", "END:VTODO",
        ]);
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "RRULE:FREQ=WEEKLY", .. People])]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Equal(1, Regex.Count(result.Text!, "^DTSTAMP", RegexOptions.Multiline));
        Assert.Equal(2, Regex.Count(result.Text!, "^UID", RegexOptions.Multiline));
        Assert.Equal(1, Regex.Count(result.Text!, "^PRODID", RegexOptions.Multiline));
    }

    [Fact]
    public void Adding_a_series_to_a_calendar_is_the_new_resource_with_my_answer()
    {
        string invitation = Text(["METHOD:REQUEST", .. SeriesHead]);

        CalendarEditResult resource = CalendarResourceEditor.ForNewResource(invitation);
        CalendarEditResult answered = CalendarResourceEditor.SetMyAnswer(resource.Text!, invitation, Me, InviteAnswer.Accepted);

        IcalCalendar edited = Edited(answered);
        Assert.DoesNotContain("METHOD", answered.Text!, StringComparison.Ordinal);
        Attendee mine = Assert.Single(edited.Events).Attendees.Single(attendee => attendee.CommonName == "Me");
        Assert.Equal("ACCEPTED", mine.ParticipationStatus);
        Assert.Null(mine.Parameters.Get("RSVP"));
    }

    [Fact]
    public void Adding_one_occurrence_to_a_calendar_is_that_occurrence_alone_with_my_answer()
    {
        string invitation = Text(["METHOD:REQUEST", .. CustomizedSouthern, .. Invited("RECURRENCE-ID;TZID=Customized Time Zone:20260713T090000", "DTSTART;TZID=Customized Time Zone:20260713T160000")]);

        CalendarEditResult resource = CalendarResourceEditor.ForNewResource(invitation);
        CalendarEditResult answered = CalendarResourceEditor.SetMyAnswer(resource.Text!, invitation, Me, InviteAnswer.Tentative);

        IcalCalendar edited = Edited(answered);
        CalendarEvent occurrence = Assert.Single(edited.Events);
        Assert.NotNull(occurrence.RecurrenceIdentifier);
        Assert.Equal("TENTATIVE", occurrence.Attendees.Single(attendee => attendee.CommonName == "Me").ParticipationStatus);
        Assert.DoesNotContain("METHOD", answered.Text!, StringComparison.Ordinal);
    }

    /// <summary>
    /// 不是 mailto: 的位址（會議室的 urn:uuid、主體的路徑）與讀不懂的屬性值：程式庫序列化時會去掉或改寫它們，
    /// 逐行修改則原樣保留，所以三個操作都可以編輯，那一行逐字不變。
    /// </summary>
    [Theory]
    [InlineData("ATTENDEE;CN=Room;CUTYPE=ROOM:urn:uuid:00000000-0000-0000-0000-000000000001")]
    [InlineData("ATTENDEE;CN=Principal:/principals/users/someone")]
    [InlineData("PRIORITY:not a number")]
    public void Content_the_library_would_not_write_back_as_it_is_is_edited_and_kept_line_for_line(string line)
    {
        string[] lines = ["DTSTART;TZID=Asia/Taipei:20260706T090000", "RRULE:FREQ=WEEKLY", line, .. People];
        string plain = Text(Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "RRULE:FREQ=WEEKLY", .. People]));
        string unusual = Text(Event("weekly@example.org", lines));
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", lines)]);

        CalendarEditResult answered = CalendarResourceEditor.SetMyAnswer(unusual, plain, Me, InviteAnswer.Accepted);
        CalendarEditResult replaced = CalendarResourceEditor.ReplaceWithInvitation(plain, invitation);
        CalendarEditResult created = CalendarResourceEditor.ForNewResource(invitation);

        Assert.All([answered, replaced, created], result =>
        {
            Assert.Equal(CalendarEditStatus.Edited, result.Status);
            Assert.Contains("\r\n" + line + "\r\n", result.Text!, StringComparison.Ordinal);
        });
        Assert.Equal(InviteParticipation.Accepted, Assert.Single(Answers(answered.Text!)));
    }

    [Fact]
    public void A_folded_mail_address_with_a_quoted_colon_in_the_name_is_edited()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "ATTENDEE;CN=\"Doe: John\";PARTSTAT=NEEDS-ACTION:mai\r\n lto:me@example.com"]));

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, copy, Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        Assert.Equal(InviteParticipation.Accepted, Assert.Single(Answers(result.Text!)));
    }

    [Fact]
    public void An_organizer_that_is_not_a_mail_address_is_kept_as_it_is_when_my_answer_is_set()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART;TZID=Asia/Taipei:20260706T090000", "ORGANIZER;CN=Bot:urn:uuid:00000000-0000-0000-0000-000000000009", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]));

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, copy, Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        Assert.Equal(copy.Replace("PARTSTAT=NEEDS-ACTION", "PARTSTAT=ACCEPTED", StringComparison.Ordinal), result.Text);
    }

    [Fact]
    public void A_zone_nobody_knows_is_left_exactly_as_it_arrived()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART;TZID=Mars/Olympus_Mons:20260706T090000", "RRULE:FREQ=WEEKLY", "EXDATE;TZID=Mars/Olympus_Mons:20260713T090000", .. People]));
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", ["DTSTART;TZID=Mars/Olympus_Mons:20260706T090000", "RRULE:FREQ=WEEKLY", .. People])]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Contains("DTSTART;TZID=Mars/Olympus_Mons:20260706T090000\r\n", result.Text!, StringComparison.Ordinal);
        Assert.Contains("EXDATE;TZID=Mars/Olympus_Mons:20260713T090000\r\n", result.Text!, StringComparison.Ordinal);
        Assert.Equal(InviteParticipation.Accepted, Assert.Single(Answers(result.Text!)));
    }

    private static string[] Exception(string identifier, string start, string summary, string mine) =>
    [
        "BEGIN:VEVENT",
        "UID:weekly@example.org",
        "DTSTAMP:20261201T010000Z",
        "SEQUENCE:2",
        $"RECURRENCE-ID;TZID=Customized Time Zone:{identifier}",
        $"DTSTART;TZID=Customized Time Zone:{start}",
        $"SUMMARY:{summary}",
        "ORGANIZER;CN=Organizer:mailto:organizer@example.org",
        mine,
        "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:bob@example.net",
        "END:VEVENT",
    ];

    /// <summary>邀請中只針對某一次的事件。</summary>
    private static string[] Invited(params string[] lines) =>
        ["BEGIN:VEVENT", "UID:weekly@example.org", "DTSTAMP:20261205T010000Z", "SEQUENCE:3", .. lines, .. People, "END:VEVENT"];

    private static IcalCalendar Edited(CalendarEditResult result)
    {
        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        return IcalCalendar.Load(result.Text!) ?? throw new InvalidOperationException("The edited text did not load.");
    }

    /// <summary>每個事件元件序列化後的文字，依檔案中的順序。</summary>
    private static List<string> Blocks(string text) => [.. EventBlock().Matches(text).Select(match => match.Value)];

    /// <summary>事件元件以外的內容：行事曆層級的屬性與 VTIMEZONE。</summary>
    private static string Remainder(string text) => EventBlock().Replace(text, string.Empty);

    private static List<CalendarEventComponent> Parsed(string text) => [.. CalendarResourceParser.Parse(text, Me).Groups.Single().Components];

    private static List<InviteParticipation?> Answers(string text) => [.. Parsed(text).Select(component => component.MyParticipation)];

    [GeneratedRegex(@"^BEGIN:VEVENT\r\n.*?^END:VEVENT\r\n", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex EventBlock();
}
