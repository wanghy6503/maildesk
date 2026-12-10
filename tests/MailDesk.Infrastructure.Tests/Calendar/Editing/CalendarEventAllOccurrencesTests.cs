using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 所有的發生：時間以系列的牆上時間平移（跨日光節約時間仍是同一個時刻），<c>EXDATE</c>、例外的識別與 <c>UNTIL</c> 一起平移，
/// 沒有移動過的例外一起移動，<c>BYDAY</c> 輪轉；不能整體移動的規則不能用這個範圍；其他欄位同步到沒有改過的例外、來賓以差異套用；
/// 規則改變時去掉不再對應的例外與排除日期、改成不重複；全天與計時互換、時區改變；重新套用是早已套用。
/// </summary>
public sealed class CalendarEventAllOccurrencesTests
{
    private static readonly CalendarTime November9 = Zoned("America/New_York", 2026, 11, 9, 9);

    /// <summary>原文沒有定義而寫入了這個時區的時間時加上的定義（依時區資料庫產生，涵蓋事件的年份）。</summary>
    private static readonly string[] TaipeiDefinition =
        ["BEGIN:VTIMEZONE", "TZID:Asia/Taipei", "BEGIN:STANDARD", "DTSTART:20260101T000000", "TZOFFSETFROM:+0800", "TZOFFSETTO:+0800", "TZNAME:CST", "END:STANDARD", "END:VTIMEZONE"];

    [Fact]
    public void Moving_the_time_shifts_the_series_its_exclusions_identifiers_and_end_by_wall_time()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("America/New_York", 2026, 11, 9, 10),
            End = Zoned("America/New_York", 2026, 11, 9, 11),
        });

        string output = Applied(result, update);
        AssertChanged(
            text,
            output,
            [
                "DTSTAMP:20261201T010000Z", "SEQUENCE:2", "DTSTART;TZID=America/New_York:20261005T090000", "DTEND;TZID=America/New_York:20261005T100000",
                "RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z", "EXDATE;TZID=America/New_York:20261012T090000",
                "DTSTAMP:20261201T010000Z", "SEQUENCE:2", "RECURRENCE-ID;TZID=America/New_York:20261019T090000",
                "DTSTAMP:20261201T010000Z", "SEQUENCE:2", "RECURRENCE-ID;TZID=America/New_York:20261102T090000",
                "DTSTART;TZID=America/New_York:20261102T090000", "DTEND;TZID=America/New_York:20261102T100000",
            ],
            [
                "DTSTAMP:" + NowStamp, "SEQUENCE:3", "DTSTART;TZID=America/New_York:20261005T100000", "DTEND;TZID=America/New_York:20261005T110000",
                "RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20270101T005959Z", "EXDATE;TZID=America/New_York:20261012T100000",
                "DTSTAMP:" + NowStamp, "SEQUENCE:3", "RECURRENCE-ID;TZID=America/New_York:20261019T100000",
                "DTSTAMP:" + NowStamp, "SEQUENCE:3", "RECURRENCE-ID;TZID=America/New_York:20261102T100000",
                "DTSTART;TZID=America/New_York:20261102T100000", "DTEND;TZID=America/New_York:20261102T110000",
            ]);
        IReadOnlyList<CalendarOccurrence> occurrences = [.. Occurrences(output, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid)];
        Assert.Equal(12, occurrences.Count);
        Assert.All(occurrences.Where(item => item.Summary != "Moved sync"), item => Assert.Equal(10, item.Start.Instant!.Value.Hour));
        Assert.Equal(W(2026, 10, 19, 11), Walls(occurrences.Where(item => item.Summary == "Moved sync")).Single());
        Assert.Equal(new DateTime(2026, 10, 26, 14, 0, 0), occurrences.Single(item => item.Start.Instant!.Value.Day == 26).StartsAt.UtcDateTime);
        Assert.Equal(new DateTime(2026, 11, 9, 15, 0, 0), occurrences.Single(item => item.Start.Instant!.Value.Month == 11 && item.Start.Instant!.Value.Day == 9).StartsAt.UtcDateTime);
    }

    [Fact]
    public void Moving_to_the_next_day_rotates_the_weekday_and_moves_every_date_but_not_a_moved_exception()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("America/New_York", 2026, 11, 10, 9),
            End = Zoned("America/New_York", 2026, 11, 10, 10),
        });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=TU;UNTIL=20270101T235959Z", added);
        Assert.Contains("EXDATE;TZID=America/New_York:20261013T090000", added);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261020T090000", added);
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20261103T090000", added);
        Assert.Contains("DTSTART;TZID=America/New_York:20261103T090000", added);
        Assert.DoesNotContain(added, line => line.StartsWith("DTSTART;TZID=America/New_York:202610", StringComparison.Ordinal) && line != "DTSTART;TZID=America/New_York:20261006T090000");
        List<DateTime> walls = Walls(Occurrences(output, "2026-10-01T00:00:00Z", "2027-01-03T00:00:00Z").Where(item => item.Uid == WeeklyUid));
        Assert.Equal(
            [W(2026, 10, 6, 9), W(2026, 10, 19, 11), W(2026, 10, 27, 9), W(2026, 11, 3, 9), W(2026, 11, 10, 9), W(2026, 11, 17, 9), W(2026, 11, 24, 9), W(2026, 12, 1, 9), W(2026, 12, 8, 9), W(2026, 12, 15, 9), W(2026, 12, 22, 9), W(2026, 12, 29, 9)],
            walls);
    }

    [Fact]
    public void Moving_a_daily_series_by_a_whole_day_twice_is_recognized_by_the_series_start()
    {
        string text = Text([.. NewYork, .. Event("daily@example.org", "DTSTART;TZID=America/New_York:20261005T090000", "DTEND;TZID=America/New_York:20261005T093000", "RRULE:FREQ=DAILY", "EXDATE;TZID=America/New_York:20261020T090000")]);
        CalendarTime target = Zoned("America/New_York", 2026, 10, 15, 9);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "daily@example.org", target, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("America/New_York", 2026, 10, 16, 9),
            End = Zoned("America/New_York", 2026, 10, 16, 9, 30),
        });

        // 移動一天之後同一個識別仍在系列中、時間也仍是看到的值：只有讀出時的系列開始能分辨已經移動過，沒有它時不套用
        string output = Applied(result, update);
        Assert.Contains("EXDATE;TZID=America/New_York:20261021T090000", Diff(text, output).Added);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Update(output, update with { SeriesStart = null }, Context()).Status);
        Assert.Equal(CalendarApplyStatus.InvalidFields, CalendarEventEditor.Update(text, update with { SeriesStart = null }, Context()).Status);
    }

    [Fact]
    public void Someone_else_moving_the_series_makes_the_time_diverged()
    {
        string text = Text(Event("daily@example.org", "DTSTART:20261005T130000Z", "DTEND:20261005T133000Z", "RRULE:FREQ=DAILY"));
        CalendarEventSnapshot snapshot = Read(text, "daily@example.org", At("2026-10-15T13:00:00Z"));
        string moved = text.Replace("DTSTART:20261005T130000Z", "DTSTART:20261005T120000Z", StringComparison.Ordinal);
        var update = new CalendarEventUpdate("daily@example.org", snapshot.Occurrence, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Start = At("2026-10-15T14:00:00Z"), End = At("2026-10-15T14:30:00Z") }, snapshot.SeriesStart);

        CalendarApplyResult result = CalendarEventEditor.Update(moved, update, Context());

        Assert.Equal(CalendarApplyStatus.NotFound, result.Status);
        Assert.Equal(CalendarApplyStatus.Diverged, CalendarEventEditor.Update(moved.Replace("RRULE:FREQ=DAILY", "RRULE:FREQ=HOURLY", StringComparison.Ordinal), update, Context()).Status);
    }

    [Theory]
    [InlineData("RRULE:FREQ=MONTHLY;BYMONTHDAY=15", 16, 14, CalendarApplyStatus.ScopeNotAvailable)]
    [InlineData("RRULE:FREQ=MONTHLY;BYMONTHDAY=15", 15, 16, CalendarApplyStatus.Applied)]
    [InlineData("RRULE:FREQ=MONTHLY;BYDAY=3TU", 16, 14, CalendarApplyStatus.ScopeNotAvailable)]
    [InlineData("RRULE:FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=15", 16, 14, CalendarApplyStatus.ScopeNotAvailable)]
    [InlineData("RRULE:FREQ=DAILY;BYHOUR=14,16", 15, 15, CalendarApplyStatus.ScopeNotAvailable)]
    [InlineData("RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,SU;WKST=MO", 16, 14, CalendarApplyStatus.ScopeNotAvailable)]
    [InlineData("RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,WE;WKST=MO", 16, 14, CalendarApplyStatus.Applied)]
    public void A_rule_that_cannot_follow_the_move_is_not_available_for_all_occurrences(string rule, int day, int hour, CalendarApplyStatus expected)
    {
        string text = Single(rule);

        (CalendarApplyResult result, _) = Edit(text, "single@example.org", At("2026-12-15T14:00:00+08:00"), CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("Asia/Taipei", 2026, 12, day, hour),
            End = Zoned("Asia/Taipei", 2026, 12, day, hour + 1),
        });

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public void Other_fields_change_in_the_series_and_in_exceptions_that_had_the_series_value()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with { Location = "Room 5", Summary = "Renamed" });

        string output = Applied(result, update);
        AssertChanged(
            text,
            output,
            [
                Unfold(FoldedSummary), "LOCATION:Room 1", "DTSTAMP:20261201T010000Z", "SEQUENCE:2",
                "LOCATION:Room 1", "DTSTAMP:20261201T010000Z", "SEQUENCE:2",
                Unfold(FoldedSummary), "DTSTAMP:20261201T010000Z", "SEQUENCE:2",
            ],
            [
                "SUMMARY;LANGUAGE=en:Renamed", "LOCATION:Room 5", "DTSTAMP:" + NowStamp, "SEQUENCE:3",
                "LOCATION:Room 5", "DTSTAMP:" + NowStamp, "SEQUENCE:3",
                "SUMMARY;LANGUAGE=en:Renamed", "DTSTAMP:" + NowStamp, "SEQUENCE:3",
            ]);
        Assert.Equal([CalendarFieldKind.Summary, CalendarFieldKind.Location], result.ChangedFields);
        Assert.Equal("Moved sync", Read(output, WeeklyUid, Zoned("America/New_York", 2026, 10, 19, 9)).Fields.Summary);
        Assert.Equal("Room 2", Read(output, WeeklyUid, Zoned("America/New_York", 2026, 11, 2, 9)).Fields.Location);
    }

    [Fact]
    public void Editing_all_occurrences_from_an_exception_writes_every_changed_field_into_that_exception()
    {
        string text = Weekly();
        CalendarTime moved = Zoned("America/New_York", 2026, 10, 19, 9);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, moved, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Summary = "Everyone",
            Start = Zoned("America/New_York", 2026, 10, 19, 12),
            End = Zoned("America/New_York", 2026, 10, 19, 13),
        });

        string output = Applied(result, update);
        CalendarEventFields target = Read(output, WeeklyUid, Zoned("America/New_York", 2026, 10, 19, 10)).Fields;
        Assert.Equal("Everyone", target.Summary);
        Assert.Equal(Zoned("America/New_York", 2026, 10, 19, 12), target.Start);
        Assert.Equal(Zoned("America/New_York", 2026, 11, 9, 10), Read(output, WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 10)).Fields.Start);
        Assert.Equal("Everyone", Read(output, WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 10)).Fields.Summary);
    }

    [Fact]
    public void Guests_are_applied_to_the_series_and_every_exception_as_a_difference()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Guests = [new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)],
        });

        string output = Applied(result, update);
        string carol = "ATTENDEE;CN=Carol;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:carol@example.net";
        string bob = "ATTENDEE;CN=Bob;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED:mailto:bob@example.net";
        string[] stamps = ["DTSTAMP:20261201T010000Z", "SEQUENCE:2"];
        string[] newStamps = ["DTSTAMP:" + NowStamp, "SEQUENCE:3"];
        AssertChanged(text, output, [bob, .. stamps, bob, .. stamps, bob, .. stamps], [carol, .. newStamps, carol, .. newStamps, carol, .. newStamps]);
        Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", output, StringComparison.Ordinal));
    }

    [Fact]
    public void Alarms_change_in_the_series_without_a_new_sequence()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-30))] });

        string output = Applied(result, update);
        AssertChanged(text, output, [TenMinutes, "DTSTAMP:20261201T010000Z"], ["TRIGGER:-PT30M", "DTSTAMP:" + NowStamp]);
    }

    [Fact]
    public void A_new_rule_removes_exceptions_and_exclusions_that_no_longer_match()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Recurrence = fields.Recurrence! with { Weekdays = CalendarWeekdays.Tuesday },
        });

        string output = Applied(result, update);
        Assert.DoesNotContain("RECURRENCE-ID", output, StringComparison.Ordinal);
        Assert.DoesNotContain("EXDATE", output, StringComparison.Ordinal);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=TU;UNTIL=20261231T235959Z\r\n", output, StringComparison.Ordinal);
        Assert.Contains("UID:other@example.org", output, StringComparison.Ordinal);
        Assert.Equal([CalendarFieldKind.Recurrence], result.ChangedFields);
    }

    [Fact]
    public void A_new_rule_keeps_exceptions_and_exclusions_that_still_match()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Recurrence = fields.Recurrence! with { Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Wednesday, Until = null, Count = 8 },
        });

        string output = Applied(result, update);
        AssertChanged(
            text,
            output,
            ["RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z", "DTSTAMP:20261201T010000Z", "SEQUENCE:2", "BEGIN:VEVENT", "UID:" + WeeklyUid, "DTSTAMP:20261201T010000Z", "SEQUENCE:2", "RECURRENCE-ID;TZID=America/New_York:20261102T090000", "DTSTART;TZID=America/New_York:20261102T090000", "DTEND;TZID=America/New_York:20261102T100000", Unfold(FoldedSummary), "LOCATION:Room 2", "DESCRIPTION:Agenda\\nItem one\\, item two", .. Meeting, "END:VEVENT"],
            ["RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=8", "DTSTAMP:" + NowStamp, "SEQUENCE:3"]);
    }

    [Fact]
    public void Removing_the_rule_makes_a_single_event_at_the_changed_time()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with { Recurrence = null });

        string output = Applied(result, update);
        Assert.DoesNotContain("RRULE:FREQ=WEEKLY", output, StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID", output, StringComparison.Ordinal);
        Assert.DoesNotContain("EXDATE", output, StringComparison.Ordinal);
        CalendarEventSnapshot single = Read(output, WeeklyUid);
        Assert.False(single.IsRecurring);
        Assert.Equal(November9, single.Fields.Start);
    }

    [Fact]
    public void An_all_day_series_becomes_timed_with_every_date_value_in_the_new_form()
    {
        string text = Text(
        [
            .. Event("days@example.org", "DTSTART;VALUE=DATE:20261201", "DTEND;VALUE=DATE:20261202", "RRULE:FREQ=WEEKLY;UNTIL=20261229", "EXDATE;VALUE=DATE:20261208", "SUMMARY:Days"),
            .. Event("days@example.org", "RECURRENCE-ID;VALUE=DATE:20261215", "DTSTART;VALUE=DATE:20261215", "DTEND;VALUE=DATE:20261216", "SUMMARY:Special"),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "days@example.org", Day(2026, 12, 22), CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("Asia/Taipei", 2026, 12, 22, 9),
            End = Zoned("Asia/Taipei", 2026, 12, 22, 10),
            TimeZone = "Asia/Taipei",
        });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("DTSTART;TZID=Asia/Taipei:20261201T090000", added);
        Assert.Contains("DTEND;TZID=Asia/Taipei:20261201T100000", added);
        Assert.Contains("RRULE:FREQ=WEEKLY;UNTIL=20261229T010000Z", added);
        Assert.Contains("EXDATE;TZID=Asia/Taipei:20261208T090000", added);
        Assert.Contains("RECURRENCE-ID;TZID=Asia/Taipei:20261215T090000", added);
        Assert.Contains("DTSTART;TZID=Asia/Taipei:20261215T090000", added);
        Assert.Contains("TZID:Asia/Taipei", added);
        Assert.Equal(
            [W(2026, 12, 1, 9), W(2026, 12, 15, 9), W(2026, 12, 22, 9), W(2026, 12, 29, 9)],
            Walls(Occurrences(output, "2026-11-30T00:00:00Z", "2027-01-31T00:00:00Z")));
    }

    [Fact]
    public void An_all_day_event_with_a_morning_alarm_becomes_timed_with_only_the_new_alarm()
    {
        string text = Text(Event("day@example.org", "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261225", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:PT9H", "END:VALARM"));

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "day@example.org", null, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("Asia/Taipei", 2026, 12, 24, 9),
            End = Zoned("Asia/Taipei", 2026, 12, 24, 10),
            TimeZone = "Asia/Taipei",
            Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
        });

        string output = Applied(result, update);
        Assert.Equal(1, output.Split("BEGIN:VALARM").Length - 1);
        Assert.Contains("TRIGGER:-PT10M\r\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("TRIGGER:PT9H", output, StringComparison.Ordinal);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromMinutes(-10))], Read(output, "day@example.org").Fields.Alarms);
        Assert.True(Read(output, "day@example.org").AlarmsEditable);
    }

    [Fact]
    public void An_all_day_series_becomes_timed_and_its_unmoved_exception_takes_the_new_alarm_too()
    {
        string[] morning = ["BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:PT9H", "END:VALARM"];
        string text = Text(
        [
            .. Event("days@example.org", ["DTSTART;VALUE=DATE:20261201", "DTEND;VALUE=DATE:20261202", "RRULE:FREQ=WEEKLY;COUNT=4", .. morning]),
            .. Event("days@example.org", ["RECURRENCE-ID;VALUE=DATE:20261208", "DTSTART;VALUE=DATE:20261208", "DTEND;VALUE=DATE:20261209", "SUMMARY:Second", .. morning]),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "days@example.org", Day(2026, 12, 15), CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("Asia/Taipei", 2026, 12, 15, 9),
            End = Zoned("Asia/Taipei", 2026, 12, 15, 10),
            TimeZone = "Asia/Taipei",
            Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
        });

        string output = Applied(result, update);
        Assert.DoesNotContain("TRIGGER:PT9H", output, StringComparison.Ordinal);
        Assert.Equal(2, output.Split("TRIGGER:-PT10M").Length - 1);
        CalendarEventSnapshot second = Read(output, "days@example.org", Zoned("Asia/Taipei", 2026, 12, 8, 9));
        Assert.Equal("Second", second.Fields.Summary);
        Assert.Equal([new CalendarAlarm(TimeSpan.FromMinutes(-10))], second.Fields.Alarms);
    }

    [Fact]
    public void Moving_and_changing_the_rule_so_the_occurrence_no_longer_exists_is_already_applied_the_second_time()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("America/New_York", 2026, 11, 9, 10),
            End = Zoned("America/New_York", 2026, 11, 9, 11),
            Recurrence = fields.Recurrence! with { Weekdays = CalendarWeekdays.Wednesday },
        });

        string output = Applied(result, update);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=WE;UNTIL=20261231T235959Z\r\n", output, StringComparison.Ordinal);
        Assert.Null(CalendarEventEditor.Read(output, WeeklyUid, Zoned("America/New_York", 2026, 11, 9, 10), Context()));
        Assert.Equal(Zoned("America/New_York", 2026, 11, 11, 10), Read(output, WeeklyUid, Zoned("America/New_York", 2026, 11, 11, 10)).Fields.Start);
    }

    [Fact]
    public void A_timed_series_becomes_all_day_with_every_value_as_a_date()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Day(2026, 11, 9),
            End = Day(2026, 11, 10),
            TimeZone = null,
        });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("DTSTART;VALUE=DATE:20261005", added);
        Assert.Contains("DTEND;VALUE=DATE:20261006", added);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231", added);
        Assert.Contains("EXDATE;VALUE=DATE:20261012", added);
        Assert.Contains("RECURRENCE-ID;VALUE=DATE:20261102", added);
        Assert.Contains("DTSTART;VALUE=DATE:20261102", added);
        Assert.Contains("RECURRENCE-ID;VALUE=DATE:20261019", added);
        Assert.Equal(13, Occurrences(output, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z", "America/New_York").Count);
    }

    [Fact]
    public void Changing_the_zone_writes_the_same_wall_times_in_the_new_zone_and_carries_its_definition()
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, fields => fields with
        {
            Start = Zoned("Europe/London", 2026, 11, 9, 9),
            End = Zoned("Europe/London", 2026, 11, 9, 10),
            TimeZone = "Europe/London",
        });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("DTSTART;TZID=Europe/London:20261005T090000", added);
        Assert.Contains("EXDATE;TZID=Europe/London:20261012T090000", added);
        Assert.Contains("RECURRENCE-ID;TZID=Europe/London:20261019T090000", added);
        Assert.Contains("TZID:Europe/London", added);
        Assert.Contains("TZID:America/New_York\r\n", output, StringComparison.Ordinal);
        Assert.All(
            Occurrences(output, "2026-10-01T00:00:00Z", "2027-01-02T00:00:00Z").Where(item => item.Uid == WeeklyUid && item.Summary != "Moved sync"),
            item => Assert.Equal(9, item.Start.Instant!.Value.Hour));
    }

    [Theory]
    [InlineData("DTSTART:20261005T130000Z", "DTEND:20261005T140000Z", "EXDATE:20261012T130000Z", "EXDATE:20261012T150000Z")]
    [InlineData("DTSTART:20261005T090000", "DTEND:20261005T100000", "EXDATE:20261012T090000", "EXDATE:20261012T110000")]
    [InlineData("DTSTART;TZID=\"(UTC+08:00) Taipei\":20261005T090000", "DTEND;TZID=\"(UTC+08:00) Taipei\":20261005T100000", "EXDATE;TZID=\"(UTC+08:00) Taipei\":20261012T090000", "EXDATE;TZID=\"(UTC+08:00) Taipei\":20261012T110000")]
    public void A_utc_floating_or_custom_zone_series_moves_in_its_own_form(string start, string end, string exclusion, string movedExclusion)
    {
        string text = Text([.. CalendarSamples.OutlookTaipei, .. Event("form@example.org", start, end, "RRULE:FREQ=WEEKLY", exclusion)]);
        CalendarEventSnapshot snapshot = Read(text, "form@example.org", Read(text, "form@example.org").Fields.Start);
        CalendarTime target = snapshot.Fields.Start;
        TimeSpan twoHours = TimeSpan.FromHours(2);
        CalendarTime Later(CalendarTime time) => time.Kind == CalendarTimeKind.Floating ? CalendarTime.FloatingAt(time.Floating!.Value + twoHours) : CalendarTime.At(time.Instant!.Value + twoHours);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "form@example.org", target, CalendarEditScope.AllOccurrences, fields => fields with { Start = Later(fields.Start), End = Later(fields.End) });

        string output = Applied(result, update);
        Assert.Contains(movedExclusion, Diff(text, output).Added);
        Assert.Equal(Later(target), Read(output, "form@example.org").Fields.Start);
    }

    [Fact]
    public void A_series_ending_with_a_duration_changes_its_duration()
    {
        string text = Text(Event("duration@example.org", "DTSTART:20261005T130000Z", "DURATION:PT1H", "RRULE:FREQ=DAILY;COUNT=3"));

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "duration@example.org", At("2026-10-06T13:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { End = At("2026-10-06T15:30:00Z") });

        string output = Applied(result, update);
        AssertChanged(text, output, ["DURATION:PT1H", "DTSTAMP:20261201T010000Z"], ["DURATION:PT2H30M", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("location")]
    [InlineData("description")]
    [InlineData("transparency")]
    [InlineData("alarms")]
    [InlineData("guests")]
    [InlineData("time")]
    [InlineData("rule")]
    public void A_single_event_changes_only_the_lines_of_the_field(string kind)
    {
        string text = Single("LOCATION:Old room", "DESCRIPTION:<p>Old</p>", "X-ALT-DESC;FMTTYPE=text/html:<p>Old</p>", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT5M", "END:VALARM");
        (string[] removed, string[] added, Func<CalendarEventFields, CalendarEventFields> change) = kind switch
        {
            "summary" => (new[] { "SUMMARY:Review" }, new[] { "SUMMARY:Final review" }, (Func<CalendarEventFields, CalendarEventFields>)(fields => fields with { Summary = "Final review" })),
            "location" => (["LOCATION:Old room"], [], fields => fields with { Location = string.Empty }),
            "description" => (["DESCRIPTION:<p>Old</p>", "X-ALT-DESC;FMTTYPE=text/html:<p>Old</p>"], ["DESCRIPTION:New"], fields => fields with { Description = "New" }),
            "transparency" => ([], ["TRANSP:TRANSPARENT"], fields => fields with { Transparency = CalendarTransparency.Free }),
            "alarms" => (["BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT5M", "END:VALARM"], [], fields => fields with { Alarms = [] }),
            "guests" => ([], ["ORGANIZER;CN=Me:mailto:me@example.com", "ATTENDEE;CN=Me;ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:me@example.com", "ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:dave@example.net"], fields => fields with { Guests = [new CalendarAttendee(new InvitePerson(null, "dave@example.net"), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)] }),
            "time" => (["DTSTART;TZID=Asia/Taipei:20261215T140000", "DTEND;TZID=Asia/Taipei:20261215T150000"], ["DTSTART;TZID=Asia/Taipei:20261216T150000", "DTEND;TZID=Asia/Taipei:20261216T170000", .. TaipeiDefinition], fields => fields with { Start = Zoned("Asia/Taipei", 2026, 12, 16, 15), End = Zoned("Asia/Taipei", 2026, 12, 16, 17) }),
            _ => ([], ["RRULE:FREQ=DAILY;COUNT=5"], fields => fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Daily, Count = 5 } }),
        };

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "single@example.org", null, CalendarEditScope.AllOccurrences, change);

        string output = Applied(result, update);
        bool visible = kind is not ("alarms" or "transparency");
        AssertChanged(text, output, [.. removed, "DTSTAMP:20261201T010000Z"], [.. added, "DTSTAMP:" + NowStamp, .. visible ? new[] { "SEQUENCE:1" } : []]);
    }
}
