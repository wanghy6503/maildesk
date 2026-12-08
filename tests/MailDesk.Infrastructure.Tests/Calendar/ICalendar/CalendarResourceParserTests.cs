using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;

namespace MailDesk.Infrastructure.Tests.Calendar.ICalendar;

/// <summary>
/// 行事曆資源的解析：依 UID 分組、例外與 THISANDFUTURE、時間與時區、描述的純文字、我的位址、時間戳記、
/// 欄位的對應，以及無法解讀與太大的資源。
/// </summary>
public sealed class CalendarResourceParserTests
{
    private static readonly string[] Me = ["me@example.com"];

    [Fact]
    public void Each_uid_becomes_a_group_in_the_order_it_first_appears()
    {
        CalendarParseResult result = Parse(
        [
            .. Event("b@example.org", "DTSTART;TZID=Asia/Taipei:20261210T090000", "RRULE:FREQ=WEEKLY", "SUMMARY:Series B"),
            .. Event("a@example.org", "DTSTART;TZID=Asia/Taipei:20261211T090000", "SUMMARY:Single A"),
            .. Event("b@example.org", "RECURRENCE-ID;TZID=Asia/Taipei:20261217T090000", "DTSTART;TZID=Asia/Taipei:20261217T140000", "SUMMARY:Moved B"),
        ]);

        Assert.Equal(CalendarResourceStatus.Readable, result.Status);
        Assert.Equal(["b@example.org", "a@example.org"], result.Groups.Select(group => group.Uid));
        Assert.Equal(["Series B", "Moved B"], result.Groups[0].Components.Select(component => component.Summary));
        Assert.Equal(["Single A"], result.Groups[1].Components.Select(component => component.Summary));
    }

    [Fact]
    public void An_event_without_a_uid_or_a_start_is_left_out_instead_of_getting_an_invented_uid()
    {
        CalendarParseResult result = Parse(
        [
            .. Event("kept@example.org", "DTSTART:20261210T010000Z"),
            "BEGIN:VEVENT", "DTSTAMP:20261201T010000Z", "DTSTART:20261211T010000Z", "SUMMARY:No uid", "END:VEVENT",
            .. Event("no-start@example.org", "SUMMARY:No start"),
        ]);

        CalendarEventGroup group = Assert.Single(result.Groups);
        Assert.Equal("kept@example.org", group.Uid);
        Assert.Single(group.Components);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a calendar at all")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:2026XX\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VTODO\r\nUID:x@example.org\r\nEND:VTODO\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nDTSTART:20261210T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\nBEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:20261210T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void A_damaged_resource_or_one_without_a_usable_event_is_unreadable(string text)
    {
        CalendarParseResult result = CalendarResourceParser.Parse(text, Me);

        Assert.Equal(CalendarResourceStatus.Unreadable, result.Status);
        Assert.Empty(result.Groups);
    }

    [Fact]
    public void A_line_separator_inside_a_value_does_not_end_the_line()
    {
        CalendarParseResult result = Parse(
        [
            "BEGIN:VEVENT",
            "DESCRIPTION:Agenda\u2028End: 11:00\u2029Begin: 12:00",
            "UID:u@example.org",
            "DTSTAMP:20261201T010000Z",
            "DTSTART:20261210T010000Z",
            "END:VEVENT",
        ]);

        CalendarEventComponent component = result.Groups.Single().Components.Single();
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), component.Stamp);
        Assert.StartsWith("Agenda", component.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_resource_over_the_limit_is_too_large_and_not_read()
    {
        string padding = "X-PADDING:" + new string('x', CalendarResourceParser.MaxLength);

        CalendarParseResult result = CalendarResourceParser.Parse(Text([.. Event("u@example.org", "DTSTART:20261210T010000Z", padding)]), Me);

        Assert.Equal(CalendarResourceStatus.TooLarge, result.Status);
        Assert.Empty(result.Groups);
    }

    [Fact]
    public void A_timed_event_has_instants_with_its_original_and_resolved_zone()
    {
        CalendarEventComponent windows = Single("DTSTART;TZID=Taipei Standard Time:20261210T090000", "DTEND;TZID=Taipei Standard Time:20261210T100000");

        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8))), windows.Start);
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(8))), windows.End);
        Assert.Equal("Taipei Standard Time", windows.TimeZone);
        Assert.Equal("Asia/Taipei", windows.ResolvedTimeZone);
    }

    [Fact]
    public void A_customized_zone_resolves_to_a_synthesized_identifier()
    {
        CalendarParseResult result = Parse([.. CustomizedSouthern, .. Event("u@example.org", "DTSTART;TZID=Customized Time Zone:20260710T090000")]);

        CalendarEventComponent component = result.Groups.Single().Components.Single();
        Assert.Equal(new DateTimeOffset(2026, 7, 10, 9, 0, 0, TimeSpan.FromHours(10)), component.Start.Instant);
        Assert.Equal("Customized Time Zone", component.TimeZone);
        Assert.StartsWith("X-MailDesk-", component.ResolvedTimeZone, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DTSTART:20261210T090000", null)]
    [InlineData("DTSTART;TZID=Not A Real Zone:20261210T090000", "Not A Real Zone")]
    public void A_floating_or_unknown_zone_keeps_the_written_zone_and_has_no_resolved_zone(string start, string? written)
    {
        CalendarEventComponent component = Single(start);

        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 10, 9, 0, 0)), component.Start);
        Assert.Equal(written, component.TimeZone);
        Assert.Null(component.ResolvedTimeZone);
    }

    [Fact]
    public void A_utc_value_has_no_original_zone_and_resolves_to_utc()
    {
        CalendarEventComponent component = Single("DTSTART;TZID=America/New_York:20261210T010000Z");

        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)), component.Start);
        Assert.Null(component.TimeZone);
        Assert.Equal("UTC", component.ResolvedTimeZone);
    }

    [Fact]
    public void Without_an_end_the_duration_gives_the_end_and_without_both_a_timed_event_has_no_length()
    {
        CalendarEventComponent lasting = Single("DTSTART;TZID=Asia/Taipei:20261210T090000", "DURATION:PT1H30M");
        CalendarEventComponent instant = Single("DTSTART;TZID=Asia/Taipei:20261210T090000");

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(8)), lasting.End.Instant);
        Assert.Equal(instant.Start, instant.End);
    }

    [Fact]
    public void An_all_day_event_has_dates_with_an_exclusive_end_and_no_zone()
    {
        CalendarEventComponent single = Single("DTSTART;VALUE=DATE:20261224");
        CalendarEventComponent spanning = Single("DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261227");

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 24)), single.Start);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 25)), single.End);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 27)), spanning.End);
        Assert.Null(single.TimeZone);
        Assert.Null(single.ResolvedTimeZone);
    }

    [Fact]
    public void An_exception_is_identified_by_its_recurrence_instant_and_this_and_future()
    {
        CalendarParseResult result = Parse(
        [
            .. Event("u@example.org", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY"),
            .. Event("u@example.org", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T140000"),
            .. Event("u@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20261221T010000Z", "DTSTART;TZID=Asia/Taipei:20261221T100000"),
        ]);

        IReadOnlyList<CalendarEventComponent> components = result.Groups.Single().Components;
        Assert.Null(components[0].RecurrenceId);
        Assert.True(components[0].IsRecurring);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 1, 0, 0, TimeSpan.Zero), components[1].RecurrenceId!.Value.Instant);
        Assert.False(components[1].IsThisAndFuture);
        Assert.False(components[1].IsRecurring);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero), components[2].RecurrenceId!.Value.Instant);
        Assert.True(components[2].IsThisAndFuture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_zoned_recurrence_identifier_is_the_instant_it_names_even_if_the_file_defines_the_zone_differently(bool wrongDefinition)
    {
        string[] wrong = ["BEGIN:VTIMEZONE", "TZID:Europe/Vienna", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0500", "TZOFFSETTO:+0500", "END:STANDARD", "END:VTIMEZONE"];
        CalendarParseResult result = Parse(
        [
            .. wrongDefinition ? wrong : [],
            .. Event("u@example.org", "DTSTART;TZID=Europe/Vienna:20260903T170000", "RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=TH"),
            .. Event("u@example.org", "RECURRENCE-ID;TZID=Europe/Vienna:20260917T170000", "DTSTART;TZID=Europe/Vienna:20260924T170000"),
        ]);

        Assert.Equal(new DateTimeOffset(2026, 9, 17, 15, 0, 0, TimeSpan.Zero), result.Groups.Single().Components[1].RecurrenceId!.Value.Instant);
    }

    [Fact]
    public void An_all_day_exception_is_identified_by_its_date()
    {
        CalendarParseResult result = Parse(
        [
            .. Event("u@example.org", "DTSTART;VALUE=DATE:20261207", "RDATE;VALUE=DATE:20261231"),
            .. Event("u@example.org", "RECURRENCE-ID;VALUE=DATE:20261231", "DTSTART;VALUE=DATE:20270102"),
        ]);

        IReadOnlyList<CalendarEventComponent> components = result.Groups.Single().Components;
        Assert.True(components[0].IsRecurring);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 31)), components[1].RecurrenceId);
    }

    [Fact]
    public void Each_component_has_its_own_stamp_and_a_missing_one_is_not_filled_with_the_current_time()
    {
        CalendarParseResult result = Parse(
        [
            .. Event("u@example.org", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY"),
            "BEGIN:VEVENT", "UID:u@example.org", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T140000", "END:VEVENT",
        ]);

        IReadOnlyList<CalendarEventComponent> components = result.Groups.Single().Components;
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), components[0].Stamp);
        Assert.Null(components[1].Stamp);
    }

    /// <summary>值不是網址的與會者（例如 urn:uuid 的會議室）Ical.Net 讀不出來，不列入與會者。</summary>
    [Fact]
    public void The_fields_of_an_event_are_mapped()
    {
        CalendarEventComponent component = Single(
            "DTSTART;TZID=Asia/Taipei:20261210T090000",
            "SEQUENCE:3",
            "SUMMARY: 產品週會 ",
            "LOCATION:3 樓會議室",
            "STATUS:TENTATIVE",
            "TRANSP:TRANSPARENT",
            "ORGANIZER;CN=王主辦:mailto:organizer@example.org",
            "ATTENDEE;CN=Chair;ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:chair@example.org",
            "ATTENDEE;ROLE=OPT-PARTICIPANT;PARTSTAT=TENTATIVE:mailto:optional@example.net",
            "ATTENDEE;ROLE=NON-PARTICIPANT:mailto:info@example.net",
            "ATTENDEE;CN=Room:urn:uuid:00000000-0000-0000-0000-000000000001",
            "ATTENDEE;CN=Board room:mailto:room@example.org");

        Assert.Equal(3, component.Sequence);
        Assert.Equal("產品週會", component.Summary);
        Assert.Equal("3 樓會議室", component.Location);
        Assert.Equal(CalendarEventStatus.Tentative, component.Status);
        Assert.Equal(CalendarTransparency.Free, component.Transparency);
        Assert.Equal(new InvitePerson("王主辦", "organizer@example.org"), component.Organizer);
        Assert.Equal(
            [
                new CalendarAttendee(new InvitePerson("Chair", "chair@example.org"), CalendarAttendeeRole.Chair, InviteParticipation.Accepted),
                new CalendarAttendee(new InvitePerson(null, "optional@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.Tentative),
                new CalendarAttendee(new InvitePerson(null, "info@example.net"), CalendarAttendeeRole.NonParticipant, InviteParticipation.NeedsAction),
                new CalendarAttendee(new InvitePerson("Board room", "room@example.org"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction),
            ],
            component.Attendees);
    }

    [Fact]
    public void Missing_status_and_transparency_mean_confirmed_and_busy_and_a_cancelled_one_is_cancelled()
    {
        CalendarEventComponent plain = Single("DTSTART:20261210T010000Z");
        CalendarEventComponent cancelled = Single("DTSTART:20261210T010000Z", "STATUS:CANCELLED", "TRANSP:OPAQUE");

        Assert.Equal((CalendarEventStatus.Confirmed, CalendarTransparency.Busy), (plain.Status, plain.Transparency));
        Assert.Equal((CalendarEventStatus.Cancelled, CalendarTransparency.Busy), (cancelled.Status, cancelled.Transparency));
        Assert.Equal(string.Empty, plain.Summary);
        Assert.Null(plain.Organizer);
        Assert.Empty(plain.Attendees);
    }

    [Fact]
    public void My_address_is_the_first_identity_in_order_that_is_an_attendee()
    {
        string[] lines =
        [
            "DTSTART:20261210T010000Z",
            "ATTENDEE;PARTSTAT=DECLINED:mailto:Alias+calendar@Example.com",
            "ATTENDEE;PARTSTAT=ACCEPTED:mailto:me@example.com",
        ];

        CalendarEventComponent byOrder = Single(["me@example.com", "alias@example.com"], lines);
        CalendarEventComponent byAlias = Single(["other@example.net", "alias@example.com"], lines);
        CalendarEventComponent none = Single(["other@example.net"], lines);

        Assert.Equal(("me@example.com", InviteParticipation.Accepted), (byOrder.MyAddress, byOrder.MyParticipation));
        Assert.Equal(("alias@example.com", InviteParticipation.Declined), (byAlias.MyAddress, byAlias.MyParticipation));
        Assert.Null(none.MyAddress);
        Assert.Null(none.MyParticipation);
    }

    [Fact]
    public void An_html_description_becomes_plain_text_with_its_line_breaks()
    {
        CalendarEventComponent component = Single(
            "DTSTART:20261210T010000Z",
            "DESCRIPTION:<p>Agenda:</p><ul><li>Budget &amp; plan</li><li>Q&amp;A</li></ul>Join: <a href=\"https://example.com/m\">link</a><br>Bye");

        // 清單的結尾與後面的文字之間留一個空行（連續的空行只留一行）
        Assert.Equal("Agenda:\nBudget & plan\nQ&A\n\nJoin: link\nBye", component.Description);
    }

    [Fact]
    public void A_plain_description_is_kept_and_the_html_version_is_used_only_without_one()
    {
        CalendarEventComponent plain = Single("DTSTART:20261210T010000Z", "DESCRIPTION:Line 1\\nIf a < b then c", "X-ALT-DESC;FMTTYPE=text/html:<b>ignored</b>");
        CalendarEventComponent alternative = Single("DTSTART:20261210T010000Z", "X-ALT-DESC;FMTTYPE=text/html:<html><body><p>Only <b>HTML</b></p></body></html>");

        Assert.Equal("Line 1\nIf a < b then c", plain.Description);
        Assert.Equal("Only HTML", alternative.Description);
    }

    [Fact]
    public void A_long_description_is_cut_at_the_limit_without_splitting_a_character()
    {
        string body = new string('a', CalendarResourceParser.MaxDescriptionLength - 1) + "😀tail";

        CalendarEventComponent component = Single("DTSTART:20261210T010000Z", "DESCRIPTION:" + body);

        Assert.Equal(CalendarResourceParser.MaxDescriptionLength - 1, component.Description.Length);
        Assert.False(char.IsHighSurrogate(component.Description[^1]));
    }

    private static CalendarParseResult Parse(string[] lines) => CalendarResourceParser.Parse(Text(lines), Me);

    private static CalendarEventComponent Single(params string[] lines) => Single(Me, lines);

    private static CalendarEventComponent Single(string[] me, string[] lines) =>
        CalendarResourceParser.Parse(Text(Event("u@example.org", lines)), me).Groups.Single().Components.Single();
}
