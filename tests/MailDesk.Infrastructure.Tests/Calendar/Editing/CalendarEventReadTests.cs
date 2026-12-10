using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 讀出事件：角色、目標的欄位（系列、例外、沒有例外的那一次）、時區、可以表示的規則與提醒、第一次、可以分割與可以移動日期，以及找不到的情形。
/// </summary>
public sealed class CalendarEventReadTests
{
    [Fact]
    public void An_occurrence_without_its_own_exception_has_the_series_fields_and_its_own_time()
    {
        CalendarEventSnapshot snapshot = Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 9));

        Assert.Equal(CalendarEventRole.Organizer, snapshot.Role);
        Assert.True(snapshot.IsRecurring);
        Assert.False(snapshot.IsException);
        Assert.False(snapshot.IsFirstOccurrence);
        Assert.True(snapshot.CanSplit);
        Assert.True(snapshot.CanMoveSeriesDates);
        Assert.Equal(Zoned("America/New_York", 2026, 10, 5, 9), snapshot.SeriesStart);
        CalendarEventFields fields = snapshot.Fields;
        Assert.Equal("Weekly sync with a summary that is long enough to have been folded by the server", fields.Summary);
        Assert.Equal("Room 1", fields.Location);
        Assert.Equal("Agenda\nItem one, item two", fields.Description);
        Assert.Equal(Zoned("America/New_York", 2026, 11, 9, 9), fields.Start);
        Assert.Equal(Zoned("America/New_York", 2026, 11, 9, 10), fields.End);
        Assert.Equal(TimeSpan.FromHours(-5), fields.Start.Instant!.Value.Offset);
        Assert.Equal("America/New_York", fields.TimeZone);
        Assert.Equal(CalendarTransparency.Busy, fields.Transparency);
        CalendarAttendee guest = Assert.Single(fields.Guests);
        Assert.Equal(new InvitePerson("Bob", "bob@example.net"), guest.Person);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromMinutes(-10))], fields.Alarms);
        Assert.True(snapshot.AlarmsEditable);
        Assert.True(snapshot.RecurrenceEditable);
        Assert.Null(snapshot.RecurrenceText);
        Assert.Equal(
            new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Weekdays = CalendarWeekdays.Monday, Until = At("2026-12-31T23:59:59Z") },
            fields.Recurrence! with { Until = At("2026-12-31T23:59:59Z") });
        Assert.Equal(At("2026-12-31T23:59:59Z").Instant!.Value.UtcTicks, fields.Recurrence!.Until!.Value.Instant!.Value.UtcTicks);
    }

    [Fact]
    public void An_occurrence_with_a_moved_exception_has_the_exception_fields_and_time()
    {
        CalendarEventSnapshot snapshot = Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 10, 19, 9));

        Assert.True(snapshot.IsException);
        Assert.Equal("Moved sync", snapshot.Fields.Summary);
        Assert.Equal(Zoned("America/New_York", 2026, 10, 19, 11), snapshot.Fields.Start);
        Assert.Equal(Zoned("America/New_York", 2026, 10, 19, 12), snapshot.Fields.End);
        Assert.Empty(snapshot.Fields.Alarms);
        Assert.NotNull(snapshot.Fields.Recurrence);
    }

    [Fact]
    public void The_first_occurrence_cannot_be_split_and_an_excluded_or_missing_one_is_not_found()
    {
        CalendarEventSnapshot first = Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 10, 5, 9));

        Assert.True(first.IsFirstOccurrence);
        Assert.False(first.CanSplit);
        Assert.Null(CalendarEventEditor.Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 10, 12, 9), Context()));
        Assert.Null(CalendarEventEditor.Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2026, 10, 13, 9), Context()));
        Assert.Null(CalendarEventEditor.Read(Weekly(), "missing@example.org", null, Context()));
        Assert.Null(CalendarEventEditor.Read(Weekly(), WeeklyUid, Zoned("America/New_York", 2027, 1, 4, 9), Context()));
    }

    [Fact]
    public void The_second_occurrence_is_first_when_the_series_start_is_excluded()
    {
        string text = Text(Event("daily@example.org", "DTSTART:20260706T010000Z", "RRULE:FREQ=DAILY", "EXDATE:20260706T010000Z"));

        Assert.True(Read(text, "daily@example.org", At("2026-07-07T01:00:00Z")).IsFirstOccurrence);
        Assert.False(Read(text, "daily@example.org", At("2026-07-08T01:00:00Z")).IsFirstOccurrence);
    }

    [Theory]
    [InlineData(null, CalendarEventRole.Organizer)]
    [InlineData("ORGANIZER:mailto:Me+work@Example.com", CalendarEventRole.Organizer)]
    [InlineData("ORGANIZER:mailto:alice@example.net", CalendarEventRole.Guest)]
    [InlineData("ORGANIZER:urn:x-uid:me-principal", CalendarEventRole.Organizer)]
    [InlineData("ORGANIZER:mailto:carol@example.net", CalendarEventRole.ReadOnly)]
    public void The_role_comes_from_the_organizer_and_my_addresses(string? organizer, CalendarEventRole expected)
    {
        string[] attendees = organizer?.Contains("carol", StringComparison.Ordinal) == true ? ["ATTENDEE:mailto:dave@example.net"] : ["ATTENDEE;PARTSTAT=ACCEPTED:mailto:me@example.com"];
        string text = Single([.. organizer is null ? [] : new[] { organizer }, .. attendees]);
        CalendarEditContext context = Context(me: ["mailto:me@example.com", "urn:x-uid:me-principal"]);

        Assert.Equal(expected, Read(text, "single@example.org", context: context).Role);
        Assert.Equal(CalendarEventRole.ReadOnly, Read(text, "single@example.org", context: Context(writable: false)).Role);
    }

    [Fact]
    public void A_guest_sees_every_attendee_except_the_organizer_and_an_organizer_does_not_see_themselves()
    {
        string guestText = Single("ORGANIZER;CN=Alice:mailto:alice@example.net", "ATTENDEE;CN=Alice;ROLE=CHAIR:mailto:alice@example.net", "ATTENDEE;CN=Me;ROLE=OPT-PARTICIPANT;PARTSTAT=TENTATIVE:mailto:me@example.com", "ATTENDEE:urn:x-uid:room");
        string organizerText = Single([.. Meeting]);

        CalendarEventFields guest = Read(guestText, "single@example.org").Fields;
        CalendarEventFields organizer = Read(organizerText, "single@example.org").Fields;

        CalendarAttendee me = Assert.Single(guest.Guests);
        Assert.Equal(new CalendarAttendee(new InvitePerson("Me", "me@example.com"), CalendarAttendeeRole.Optional, InviteParticipation.Tentative), me);
        Assert.Equal("bob@example.net", Assert.Single(organizer.Guests).Person.Address);
    }

    [Theory]
    [InlineData("DTSTART;TZID=Taipei Standard Time:20261215T140000", "Asia/Taipei", "2026-12-15T14:00:00+08:00")]
    [InlineData("DTSTART;TZID=/example.org/2026a/Asia/Taipei:20261215T140000", "Asia/Taipei", "2026-12-15T14:00:00+08:00")]
    [InlineData("DTSTART:20261215T060000Z", "UTC", "2026-12-15T06:00:00+00:00")]
    [InlineData("DTSTART;TZID=Asia/Calcutta:20261215T140000", "Asia/Kolkata", "2026-12-15T14:00:00+05:30")]
    public void A_zone_known_to_the_database_is_read_as_its_canonical_name(string start, string zone, string expected)
    {
        string text = Text(Event("zoned@example.org", start));

        CalendarEventFields fields = Read(text, "zoned@example.org").Fields;

        Assert.Equal(zone, fields.TimeZone);
        Assert.Equal(At(expected), fields.Start);
        Assert.Equal(TimeSpan.Parse(expected[^6..].Replace("+", string.Empty, StringComparison.Ordinal), System.Globalization.CultureInfo.InvariantCulture), fields.Start.Instant!.Value.Offset);
    }

    [Fact]
    public void A_zone_defined_only_in_the_file_keeps_its_name_and_an_unknown_one_is_floating()
    {
        string defined = Text([.. CalendarSamples.OutlookTaipei, .. Event("custom@example.org", "DTSTART;TZID=\"(UTC+08:00) Taipei\":20261215T140000")]);
        string unknown = Text(Event("unknown@example.org", "DTSTART;TZID=Nowhere Standard:20261215T140000", "DTEND;TZID=Nowhere Standard:20261215T150000"));
        string floating = Text(Event("floating@example.org", "DTSTART:20261215T140000"));

        CalendarEventFields custom = Read(defined, "custom@example.org").Fields;
        CalendarEventFields nowhere = Read(unknown, "unknown@example.org").Fields;
        CalendarEventFields plain = Read(floating, "floating@example.org").Fields;

        Assert.Equal("(UTC+08:00) Taipei", custom.TimeZone);
        Assert.Equal(At("2026-12-15T14:00:00+08:00"), custom.Start);
        Assert.Equal("Nowhere Standard", nowhere.TimeZone);
        Assert.Equal(Floating(2026, 12, 15, 14), nowhere.Start);
        Assert.Null(plain.TimeZone);
        Assert.Equal(Floating(2026, 12, 15, 14), plain.Start);
        Assert.Equal(plain.Start, plain.End);
    }

    [Theory]
    [InlineData("DTSTART:20261215T090000Z", "DTEND:20261215T080000Z")]
    [InlineData("DTSTART;VALUE=DATE:20261215", "DTEND;VALUE=DATE:20261215")]
    [InlineData("DTSTART;VALUE=DATE:20261215", "DTEND:20261217T030000Z")]
    [InlineData("DTSTART;TZID=Asia/Taipei:20261215T090000", "DTEND;TZID=Europe/London:20261215T030000")]
    [InlineData("DTSTART;TZID=UTC:20261215T090000", "DTEND;TZID=UTC:20261215T100000")]
    [InlineData("DTSTART;TZID=America/New_York:20260308T023000", "DTEND;TZID=America/New_York:20260308T033000")]
    [InlineData("DTSTART:20261215T090000", "DTEND:20261215T083000")]
    [InlineData("DTSTART:20261215T090000Z", "DURATION:P1DT2H")]
    [InlineData("DTSTART;TZID=America/New_York:20261031T090000", "DURATION:P1D")]
    public void Times_are_read_exactly_as_the_resource_parser_reads_them(string start, string end)
    {
        string text = Text(Event("times@example.org", start, end));

        CalendarEventFields fields = Read(text, "times@example.org").Fields;
        CalendarEventComponent parsed = Assert.Single(Parsed(text, "times@example.org").Components);

        Assert.Equal(parsed.Start, fields.Start);
        Assert.Equal(parsed.End, fields.End);
        Assert.Equal(parsed.Start.Instant?.Offset, fields.Start.Instant?.Offset);
        Assert.Equal(parsed.End.Instant?.Offset, fields.End.Instant?.Offset);
    }

    [Fact]
    public void An_all_day_event_has_dates_and_no_zone()
    {
        string text = Text(Event("day@example.org", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261226", "TRANSP:TRANSPARENT"));

        CalendarEventFields fields = Read(text, "day@example.org").Fields;

        Assert.True(fields.IsAllDay);
        Assert.Equal(Day(2026, 12, 24), fields.Start);
        Assert.Equal(Day(2026, 12, 26), fields.End);
        Assert.Null(fields.TimeZone);
        Assert.Equal(CalendarTransparency.Free, fields.Transparency);
    }

    [Theory]
    [InlineData("RRULE:FREQ=DAILY;INTERVAL=3", CalendarFrequency.Daily)]
    [InlineData("RRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR;WKST=SU", CalendarFrequency.Weekly)]
    [InlineData("RRULE:FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=10", CalendarFrequency.Monthly)]
    [InlineData("RRULE:freq=monthly;byday=2TU", CalendarFrequency.Monthly)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=15", CalendarFrequency.Yearly)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=-1TH", CalendarFrequency.Yearly)]
    [InlineData("RRULE:FREQ=YEARLY", CalendarFrequency.Yearly)]
    public void A_rule_the_editor_can_show_is_read_as_a_rule(string rule, CalendarFrequency frequency)
    {
        CalendarEventSnapshot snapshot = Read(Single(rule), "single@example.org", At("2026-12-15T14:00:00+08:00"));

        Assert.True(snapshot.RecurrenceEditable);
        Assert.Null(snapshot.RecurrenceText);
        Assert.Equal(frequency, snapshot.Fields.Recurrence!.Frequency);
    }

    [Theory]
    [InlineData("RRULE:FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=-1")]
    [InlineData("RRULE:FREQ=DAILY;BYHOUR=9,14")]
    [InlineData("RRULE:FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR")]
    [InlineData("RRULE:FREQ=MONTHLY;BYMONTHDAY=1,15")]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=3")]
    [InlineData("RRULE:FREQ=WEEKLY;COUNT=1000")]
    [InlineData("RRULE:FREQ=HOURLY;INTERVAL=4")]
    [InlineData("RRULE:FREQ=YEARLY;BYWEEKNO=20;BYDAY=MO")]
    public void A_rule_the_editor_cannot_show_is_read_only_with_its_text(string rule)
    {
        CalendarEventSnapshot snapshot = Read(Single(rule), "single@example.org", At("2026-12-15T14:00:00+08:00"));

        Assert.False(snapshot.RecurrenceEditable);
        Assert.Null(snapshot.Fields.Recurrence);
        Assert.Equal(rule["RRULE:".Length..], snapshot.RecurrenceText);
    }

    [Fact]
    public void Two_rules_or_extra_dates_are_read_only_and_two_rules_cannot_be_split()
    {
        string two = Single("RRULE:FREQ=WEEKLY;BYDAY=TU", "RRULE:FREQ=WEEKLY;BYDAY=TH");
        string dates = Single("RRULE:FREQ=WEEKLY", "RDATE;TZID=Asia/Taipei:20261218T140000");

        CalendarEventSnapshot twoRules = Read(two, "single@example.org", At("2026-12-17T14:00:00+08:00"));
        CalendarEventSnapshot withDates = Read(dates, "single@example.org", At("2026-12-22T14:00:00+08:00"));

        Assert.False(twoRules.RecurrenceEditable);
        Assert.Equal("FREQ=WEEKLY;BYDAY=TU\nFREQ=WEEKLY;BYDAY=TH", twoRules.RecurrenceText);
        Assert.False(twoRules.CanSplit);
        Assert.False(withDates.RecurrenceEditable);
        Assert.True(withDates.CanSplit);
    }

    [Theory]
    [InlineData("RRULE:FREQ=WEEKLY;BYDAY=MO,WE", true)]
    [InlineData("RRULE:FREQ=MONTHLY;BYMONTHDAY=15", false)]
    [InlineData("RRULE:FREQ=MONTHLY;BYDAY=2TU", false)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=15", false)]
    [InlineData("RRULE:FREQ=DAILY;BYHOUR=9", true)]
    public void Series_dates_can_be_moved_only_when_the_rule_has_no_date_parts_besides_plain_weekdays(string rule, bool expected) =>
        Assert.Equal(expected, Read(Single(rule), "single@example.org", At("2026-12-15T14:00:00+08:00")).CanMoveSeriesDates);

    [Theory]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER:-PT15M" }, true, -15)]
    [InlineData(new[] { "ACTION:AUDIO", "TRIGGER;RELATED=START:-P1D" }, true, -1440)]
    [InlineData(new[] { "ACTION:NONE", "TRIGGER;VALUE=DATE-TIME:19760401T005545Z" }, true, null)]
    [InlineData(new[] { "ACTION:EMAIL", "TRIGGER:-PT15M", "ATTENDEE:mailto:me@example.com" }, false, null)]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER;RELATED=END:-PT15M" }, false, null)]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER;VALUE=DATE-TIME:20261215T050000Z" }, false, null)]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER:-PT15M", "REPEAT:2", "DURATION:PT5M" }, false, null)]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER:PT15M" }, false, null)]
    [InlineData(new[] { "ACTION:DISPLAY", "TRIGGER:-P5W" }, false, null)]
    public void Alarms_are_editable_only_when_every_one_is_a_time_before_the_start(string[] alarm, bool editable, int? minutes)
    {
        string text = Single(["BEGIN:VALARM", .. alarm, "END:VALARM"]);

        CalendarEventSnapshot snapshot = Read(text, "single@example.org");

        Assert.Equal(editable, snapshot.AlarmsEditable);
        Assert.Equal(minutes is { } value ? [new CalendarAlarm(TimeSpan.FromMinutes(value))] : [], snapshot.Fields.Alarms);
    }

    [Fact]
    public void An_all_day_event_can_have_an_alarm_later_on_its_day()
    {
        string text = Text(Event("day@example.org", "DTSTART;VALUE=DATE:20261224", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:PT9H", "END:VALARM"));

        CalendarEventSnapshot snapshot = Read(text, "day@example.org");

        Assert.True(snapshot.AlarmsEditable);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(9))], snapshot.Fields.Alarms);
    }

    [Fact]
    public void A_resource_with_only_exceptions_reads_each_one_as_a_single_event()
    {
        string text = Text(
        [
            .. Event("invited@example.org", "RECURRENCE-ID:20261215T060000Z", "DTSTART:20261215T070000Z", "SUMMARY:Second", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
            .. Event("invited@example.org", "RECURRENCE-ID:20261222T060000Z", "DTSTART:20261222T060000Z", "SUMMARY:Third", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
        ]);

        CalendarEventSnapshot snapshot = Read(text, "invited@example.org", At("2026-12-22T06:00:00Z"));

        Assert.False(snapshot.IsRecurring);
        Assert.Equal(At("2026-12-22T06:00:00Z"), snapshot.Occurrence);
        Assert.Equal("Third", snapshot.Fields.Summary);
        Assert.Equal(CalendarEventRole.Guest, snapshot.Role);
        Assert.False(snapshot.RecurrenceEditable);
        Assert.False(snapshot.CanSplit);
    }

    [Fact]
    public void An_occurrence_after_a_this_and_future_exception_has_its_time_and_fields()
    {
        string text = Text(
        [
            .. Event("range@example.org", "DTSTART:20260706T010000Z", "DTEND:20260706T020000Z", "RRULE:FREQ=WEEKLY", "SUMMARY:Before"),
            .. Event("range@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", "DTSTART:20260720T030000Z", "DTEND:20260720T040000Z", "SUMMARY:After"),
        ]);

        CalendarEventSnapshot snapshot = Read(text, "range@example.org", At("2026-08-03T01:00:00Z"));

        Assert.Equal("After", snapshot.Fields.Summary);
        Assert.Equal(At("2026-08-03T03:00:00Z"), snapshot.Fields.Start);
        Assert.False(snapshot.IsException);
    }

    [Theory]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:20261215T060000Z\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:2026-12-15\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:20261215T060000Z\r\nDURATION:P1Y\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:20261215T060000Z\r\nRRULE:FREQ=WEEKLY;X-NAME=1\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("")]
    public void A_broken_text_is_not_read(string text) => Assert.Null(CalendarEventEditor.Read(text, "x@example.org", null, Context()));
}
