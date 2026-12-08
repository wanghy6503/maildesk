using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Invites;
using static MailDesk.Infrastructure.Tests.Invites.InviteSamples;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 行事曆檔的解析：方法、時區（檔內的 VTIMEZONE、IANA 與 Windows 的名稱、UTC 與浮動）、全天、重複規則的摘要、
/// 取消與更新、回覆、主辦人與與會者，以及損毀的檔案不顯示卡片。
/// </summary>
public sealed class CalendarInviteParserTests
{
    [Fact]
    public void A_request_yields_the_event_with_its_organizer_attendees_and_location()
    {
        CalendarInvite invite = Parse(Request());

        Assert.Equal(InviteMethod.Request, invite.Method);
        Assert.Equal("meeting-1@example.org", invite.Uid);
        Assert.Equal(0, invite.Sequence);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero), invite.Stamp);
        Assert.Equal("產品週會", invite.Summary);
        Assert.Equal("3 樓會議室", invite.Location);
        Assert.Equal(new InvitePerson("王主辦", "organizer@example.org"), invite.Organizer);
        Assert.Equal(
            [
                new InviteAttendee(new InvitePerson("林雨晴", "me@example.com"), InviteParticipation.NeedsAction),
                new InviteAttendee(new InvitePerson("Bob", "bob@example.net"), InviteParticipation.Accepted),
            ],
            invite.Attendees);
        Assert.False(invite.IsCancelled);
        Assert.Null(invite.Recurrence);
        Assert.False(invite.IsSingleOccurrence);
    }

    [Fact]
    public void An_iana_time_zone_is_resolved_by_the_time_zone_database()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=America/New_York:20260710T090000", "DTEND;TZID=America/New_York:20260710T103000")));

        Assert.Equal(new DateTimeOffset(2026, 7, 10, 9, 0, 0, TimeSpan.FromHours(-4)), invite.Time.Start);
        Assert.Equal(new DateTimeOffset(2026, 7, 10, 10, 30, 0, TimeSpan.FromHours(-4)), invite.Time.End);
        Assert.Equal("America/New_York", invite.Time.TimeZone);
        Assert.False(invite.Time.IsAllDay);
    }

    [Fact]
    public void A_known_name_wins_over_a_wrong_vtimezone_in_the_file()
    {
        string wrongZone = "BEGIN:VTIMEZONE\nTZID:America/New_York\nBEGIN:STANDARD\nDTSTART:16010101T000000\nTZOFFSETFROM:+0000\nTZOFFSETTO:+0000\nEND:STANDARD\nEND:VTIMEZONE";

        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", wrongZone, Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=America/New_York:20260115T090000")));

        Assert.Equal(TimeSpan.FromHours(-5), invite.Time.Start.Offset);
    }

    [Fact]
    public void A_windows_time_zone_name_is_mapped_to_its_iana_zone()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Taipei Standard Time:20261210T090000", "DTEND;TZID=Taipei Standard Time:20261210T100000")));

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8)), invite.Time.Start);
        Assert.Equal("Taipei Standard Time", invite.Time.TimeZone);
    }

    [Theory]
    [InlineData("20260710T090000", -4)]
    [InlineData("20260115T090000", -5)]
    [InlineData("20261101T013000", -4)]
    [InlineData("20261101T030000", -5)]
    public void A_custom_vtimezone_in_the_file_gives_the_offset_of_the_observance_in_effect(string start, int hours)
    {
        // 參數值含冒號，依規則以引號括住（Outlook 也是這樣寫）
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", EasternZone, Event("u@example.org", 0, "20261201T010000Z", $"DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":{start}")));

        Assert.Equal(TimeSpan.FromHours(hours), invite.Time.Start.Offset);
        Assert.Equal("(UTC-05:00) Eastern Time (US & Canada)", invite.Time.TimeZone);
    }

    [Fact]
    public void A_skipped_wall_time_in_a_zone_defined_in_the_file_moves_forward()
    {
        // 3 月 8 日 02:00 直接跳到 03:00；02:30 不存在，往後移到 03:30（-04:00）
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", EasternZone, Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":20260308T023000")));

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-4)), invite.Time.Start);
    }

    [Fact]
    public void A_duration_in_a_zone_defined_in_the_file_gives_the_end()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", EasternZone, Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":20260710T090000", "DURATION:PT1H")));

        Assert.Equal(new DateTimeOffset(2026, 7, 10, 10, 0, 0, TimeSpan.FromHours(-4)), invite.Time.End);
    }

    [Fact]
    public void A_tzid_with_a_slash_prefix_is_resolved_without_the_slash()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=/Europe/Vienna:20260917T170000")));

        Assert.Equal(new DateTimeOffset(2026, 9, 17, 17, 0, 0, TimeSpan.FromHours(2)), invite.Time.Start);
        Assert.Equal("/Europe/Vienna", invite.Time.TimeZone);
    }

    [Fact]
    public void A_utc_time_has_no_original_time_zone()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART:20261210T010000Z", "DTEND:20261210T020000Z")));

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero), invite.Time.Start);
        Assert.Null(invite.Time.TimeZone);
    }

    [Theory]
    [InlineData("DTSTART:20261210T090000")]
    [InlineData("DTSTART;TZID=Not A Real Zone:20261210T090000")]
    public void A_floating_time_or_an_unknown_zone_without_a_definition_is_local_time(string start)
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", start)));

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8)), invite.Time.Start);
        Assert.Null(invite.Time.TimeZone);
        Assert.Equal(invite.Time.Start, invite.Time.End);
    }

    [Fact]
    public void The_end_is_computed_from_the_duration_when_there_is_no_end()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "DURATION:PT1H30M")));

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(8)), invite.Time.End);
    }

    [Fact]
    public void An_all_day_event_has_dates_with_an_exclusive_end()
    {
        CalendarInvite single = Parse(InviteSamples.Calendar("REQUEST", Event("a@example.org", 0, "20261201T010000Z", "DTSTART;VALUE=DATE:20261224")));
        CalendarInvite spanning = Parse(InviteSamples.Calendar("REQUEST", Event("b@example.org", 0, "20261201T010000Z", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261227")));

        Assert.True(single.Time.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 24), single.Time.Start.Date);
        Assert.Equal(new DateTime(2026, 12, 25), single.Time.End.Date);
        Assert.Null(single.Time.TimeZone);
        Assert.Equal(new DateTime(2026, 12, 27), spanning.Time.End.Date);
    }

    [Fact]
    public void A_weekly_rule_with_days_and_a_count_is_summarized()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=10")));

        InviteRecurrence recurrence = Assert.IsType<InviteRecurrence>(invite.Recurrence);
        Assert.Equal(InviteFrequency.Weekly, recurrence.Frequency);
        Assert.Equal(2, recurrence.Interval);
        Assert.Equal([new InviteWeekday(DayOfWeek.Monday, 0), new InviteWeekday(DayOfWeek.Wednesday, 0)], recurrence.Weekdays);
        Assert.Equal(10, recurrence.Count);
        Assert.Null(recurrence.Until);
        Assert.False(recurrence.HasOtherParts);
    }

    [Fact]
    public void A_monthly_rule_on_the_second_tuesday_until_a_utc_time_ends_on_the_local_date()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261208T090000", "RRULE:FREQ=MONTHLY;BYDAY=2TU;UNTIL=20270630T160000Z")));

        InviteRecurrence recurrence = Assert.IsType<InviteRecurrence>(invite.Recurrence);
        Assert.Equal(InviteFrequency.Monthly, recurrence.Frequency);
        Assert.Equal([new InviteWeekday(DayOfWeek.Tuesday, 2)], recurrence.Weekdays);
        Assert.Equal(new DateOnly(2027, 7, 1), recurrence.Until);
        Assert.Null(recurrence.Count);
    }

    [Fact]
    public void A_monthly_rule_on_the_last_day_and_a_dated_end_for_an_all_day_event()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;VALUE=DATE:20261231", "RRULE:FREQ=MONTHLY;BYMONTHDAY=-1;UNTIL=20271231")));

        InviteRecurrence recurrence = Assert.IsType<InviteRecurrence>(invite.Recurrence);
        Assert.Equal([-1], recurrence.MonthDays);
        Assert.Equal(new DateOnly(2027, 12, 31), recurrence.Until);
    }

    [Theory]
    [InlineData("RRULE:FREQ=DAILY;INTERVAL=3", InviteFrequency.Daily, false)]
    [InlineData("RRULE:FREQ=YEARLY", InviteFrequency.Yearly, false)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=12", InviteFrequency.Yearly, false)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", InviteFrequency.Yearly, true)]
    [InlineData("RRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", InviteFrequency.Monthly, true)]
    [InlineData("RRULE:FREQ=HOURLY;INTERVAL=6", InviteFrequency.Other, false)]
    public void Other_rules_report_their_frequency_and_whether_the_summary_leaves_parts_out(string rule, InviteFrequency frequency, bool otherParts)
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261208T090000", rule)));

        InviteRecurrence recurrence = Assert.IsType<InviteRecurrence>(invite.Recurrence);
        Assert.Equal(frequency, recurrence.Frequency);
        Assert.Equal(otherParts, recurrence.HasOtherParts);
    }

    [Fact]
    public void A_cancellation_and_a_cancelled_status_are_both_cancelled()
    {
        CalendarInvite cancel = Parse(InviteSamples.Calendar("CANCEL", Event("u@example.org", 1)));
        CalendarInvite status = Parse(InviteSamples.Calendar("REQUEST", Event("v@example.org", 1, "20261201T010000Z", [.. DefaultLines, "STATUS:CANCELLED"])));

        Assert.Equal(InviteMethod.Cancel, cancel.Method);
        Assert.True(cancel.IsCancelled);
        Assert.Equal(InviteMethod.Request, status.Method);
        Assert.True(status.IsCancelled);
    }

    [Fact]
    public void An_update_with_a_higher_sequence_or_a_later_stamp_is_newer()
    {
        CalendarInvite original = Parse(Request(sequence: 1, stamp: "20261201T010000Z"));
        CalendarInvite update = Parse(Request(sequence: 2, stamp: "20261130T010000Z"));
        CalendarInvite restamped = Parse(Request(sequence: 1, stamp: "20261202T010000Z"));
        CalendarInvite other = Parse(Request(uid: "other@example.org", sequence: 9));

        Assert.Equal(2, update.Sequence);
        Assert.True(update.IsNewerThan(original));
        Assert.False(original.IsNewerThan(update));
        Assert.True(restamped.IsNewerThan(original));
        Assert.False(original.IsNewerThan(original));
        Assert.False(other.IsNewerThan(original));
    }

    [Fact]
    public void A_reply_carries_the_attendee_and_their_answer()
    {
        CalendarInvite reply = Parse(InviteSamples.Calendar("REPLY", Event("u@example.org", 0, "20261202T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ORGANIZER:mailto:me@example.com", "ATTENDEE;CN=Bob;PARTSTAT=DECLINED:mailto:bob@example.net")));

        Assert.Equal(InviteMethod.Reply, reply.Method);
        Assert.Equal([new InviteAttendee(new InvitePerson("Bob", "bob@example.net"), InviteParticipation.Declined)], reply.Attendees);
    }

    [Theory]
    [InlineData("PUBLISH")]
    [InlineData("COUNTER")]
    [InlineData(null)]
    public void Other_methods_are_other(string? method)
    {
        Assert.Equal(InviteMethod.Other, Parse(InviteSamples.Calendar(method, Event())).Method);
    }

    [Fact]
    public void The_whole_series_represents_the_file_when_an_occurrence_is_also_present()
    {
        string occurrence = Event("u@example.org", 1, "20261201T010000Z", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T140000", "SUMMARY:改到下午");
        string series = Event("u@example.org", 1, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY", "SUMMARY:週會");

        CalendarInvite both = Parse(InviteSamples.Calendar("REQUEST", occurrence, series));
        CalendarInvite single = Parse(InviteSamples.Calendar("REQUEST", occurrence));

        Assert.Equal("週會", both.Summary);
        Assert.False(both.IsSingleOccurrence);
        Assert.Equal("改到下午", single.Summary);
        Assert.True(single.IsSingleOccurrence);
    }

    [Fact]
    public void Only_mail_addresses_become_attendee_addresses_and_they_are_decoded()
    {
        CalendarInvite invite = Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261210T090000", "ATTENDEE;CN=Room:urn:uuid:00000000-0000-0000-0000-000000000001", "ATTENDEE:MAILTO:Upper%2Bcase@example.net")));

        Assert.All(invite.Attendees, attendee => Assert.True(attendee.Person.Address.Length == 0 || attendee.Person.Address.Contains('@', StringComparison.Ordinal)));
        Assert.Contains(invite.Attendees, attendee => attendee.Person.Address == "Upper+case@example.net");
        Assert.Null(invite.Organizer);
    }

    [Fact]
    public void A_file_without_a_stamp_has_no_stamp_instead_of_the_current_time()
    {
        string withoutStamp = InviteSamples.Calendar("REQUEST", "BEGIN:VEVENT\nUID:u@example.org\nDTSTART;TZID=Asia/Taipei:20261210T090000\nEND:VEVENT");

        Assert.Null(Parse(withoutStamp).Stamp);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a calendar at all")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x@example.org\r\nDTSTART:2026XX\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VTODO\r\nUID:x@example.org\r\nEND:VTODO\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nDTSTART:20261210T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void A_damaged_file_or_one_without_an_event_yields_no_invite(string text)
    {
        Assert.Null(CalendarInviteParser.Parse(text, Taipei));
    }

    [Fact]
    public void A_file_larger_than_the_limit_is_not_parsed()
    {
        string padding = "X-PADDING:" + new string('x', CalendarInviteParser.MaxLength);

        Assert.Null(CalendarInviteParser.Parse(InviteSamples.Calendar("REQUEST", Event("u@example.org", 0, "20261201T010000Z", [.. DefaultLines, padding])), Taipei));
    }

    /// <summary>每秒重複的觀測規則若被展開，從 1970 年到事件的時間要數十億次；解析只看每年的規則，所以立即完成。</summary>
    [Fact(Timeout = 30_000)]
    public async Task A_time_zone_with_a_frequent_rule_does_not_expand_it()
    {
        string hostile = "BEGIN:VTIMEZONE\nTZID:Hostile\nBEGIN:STANDARD\nDTSTART:19700101T000000\nRRULE:FREQ=SECONDLY\nTZOFFSETFROM:+0100\nTZOFFSETTO:+0100\nEND:STANDARD\nEND:VTIMEZONE";

        CalendarInvite invite = await Task.Run(
            () => Parse(InviteSamples.Calendar("REQUEST", hostile, Event("u@example.org", 0, "20261201T010000Z", "DTSTART;TZID=Hostile:20261210T090000"))),
            TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromHours(1), invite.Time.Start.Offset);
    }

    private static CalendarInvite Parse(string text) =>
        CalendarInviteParser.Parse(text, Taipei) ?? throw new InvalidOperationException("The sample did not parse.");
}
