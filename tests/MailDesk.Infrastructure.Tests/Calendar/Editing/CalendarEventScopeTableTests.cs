using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 範圍與欄位的對照表：所有的發生與這一次及之後對每一種欄位的修改都寫入、讀回符合、不能表示的內容與其他事件逐字保留；
/// 以 Windows 時區名稱、只有例外的資源與 <c>THISANDFUTURE</c> 的系列的修改。
/// </summary>
public sealed class CalendarEventScopeTableTests
{
    private static readonly CalendarTime November9 = Zoned("America/New_York", 2026, 11, 9, 9);

    private static readonly CalendarTime November16 = Zoned("America/New_York", 2026, 11, 16, 9);

    public static TheoryData<string> Kinds => ["summary", "location", "description", "transparency", "alarms", "guests", "time", "rule"];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void All_occurrences_of_a_series_get_each_kind_of_change(string kind)
    {
        string text = Weekly();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, WeeklyUid, November9, CalendarEditScope.AllOccurrences, Change(kind));

        string output = Applied(result, update);
        Assert.Equal([KindOf(kind)], result.ChangedFields);
        AssertKept(text, output);
        CalendarTime later = kind == "time" ? Zoned("America/New_York", 2026, 11, 16, 10) : kind == "rule" ? Zoned("America/New_York", 2026, 11, 18, 9) : November16;
        AssertValue(Read(output, WeeklyUid, later).Fields, kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void This_and_following_gets_each_kind_of_change_in_the_rest_only(string kind)
    {
        string text = Weekly();
        CalendarEventSnapshot snapshot = Read(text, WeeklyUid, November9);
        var update = new CalendarEventUpdate(WeeklyUid, November9, CalendarEditScope.ThisAndFollowing, snapshot.Fields, Change(kind)(snapshot.Fields), snapshot.SeriesStart);

        CalendarSplitResult result = CalendarEventEditor.Split(text, update, "rest@maildesk", Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Equal([KindOf(kind)], result.ChangedFields);
        AssertKept(text, Readable(result.Original));
        Readable(result.Remainder);
        Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", result.Remainder!, StringComparison.Ordinal));
        CalendarTime first = kind == "time" ? Zoned("America/New_York", 2026, 11, 9, 10) : November9;
        CalendarEventFields rest = Read(result.Remainder!, "rest@maildesk", first).Fields;
        AssertValue(rest, kind);
        CalendarEventFields before = Read(result.Original!, WeeklyUid, Zoned("America/New_York", 2026, 10, 26, 9)).Fields;
        Assert.Equal(snapshot.Fields.Summary, before.Summary);
        Assert.Equal(snapshot.Fields.Location, before.Location);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Split(result.Original!, update, "rest@maildesk", Context()).Status);
    }

    [Fact]
    public void A_series_in_a_windows_zone_keeps_the_windows_name_when_moved_or_given_an_exception()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:W. Europe Standard Time", "BEGIN:STANDARD", "DTSTART:16010101T030000", "TZOFFSETFROM:+0200", "TZOFFSETTO:+0100", "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=10", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:16010101T020000", "TZOFFSETFROM:+0100", "TZOFFSETTO:+0200", "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=3", "END:DAYLIGHT", "END:VTIMEZONE",
        ];
        string text = Text([.. zone, .. Event("outlook@example.org", "DTSTART;TZID=W. Europe Standard Time:20261019T090000", "DTEND;TZID=W. Europe Standard Time:20261019T100000", "RRULE:FREQ=WEEKLY;BYDAY=MO", "SUMMARY:Outlook")]);
        CalendarTime november = Zoned("Europe/Berlin", 2026, 11, 2, 9);

        CalendarEventSnapshot snapshot = Read(text, "outlook@example.org", november);
        (CalendarApplyResult moved, CalendarEventUpdate moveUpdate) = Edit(text, "outlook@example.org", november, CalendarEditScope.AllOccurrences, fields => fields with { Start = Zoned("Europe/Berlin", 2026, 11, 2, 10), End = Zoned("Europe/Berlin", 2026, 11, 2, 11) });
        (CalendarApplyResult once, CalendarEventUpdate onceUpdate) = Edit(text, "outlook@example.org", november, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Once" });

        Assert.Equal("Europe/Berlin", snapshot.Fields.TimeZone);
        AssertChanged(
            text,
            Applied(moved, moveUpdate),
            ["DTSTART;TZID=W. Europe Standard Time:20261019T090000", "DTEND;TZID=W. Europe Standard Time:20261019T100000", "DTSTAMP:20261201T010000Z"],
            ["DTSTART;TZID=W. Europe Standard Time:20261019T100000", "DTEND;TZID=W. Europe Standard Time:20261019T110000", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
        Assert.Contains("RECURRENCE-ID;TZID=W. Europe Standard Time:20261102T090000", Diff(text, Applied(once, onceUpdate)).Added);
    }

    [Fact]
    public void An_exception_in_a_resource_without_its_series_is_edited_as_a_single_event()
    {
        string text = Text(
        [
            .. Event("invited@example.org", "RECURRENCE-ID:20261215T060000Z", "DTSTART:20261215T070000Z", "DTEND:20261215T080000Z", "SUMMARY:Second", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
            .. Event("invited@example.org", "RECURRENCE-ID:20261222T060000Z", "DTSTART:20261222T060000Z", "DTEND:20261222T070000Z", "SUMMARY:Third", "ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:me@example.com"),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "invited@example.org", At("2026-12-22T06:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))] });

        string output = Applied(result, update);
        AssertChanged(text, output, [], ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", "TRIGGER:-PT10M", "END:VALARM"]);
        Assert.Contains("SUMMARY:Third\r\nORGANIZER:mailto:alice@example.net\r\nATTENDEE:mailto:me@example.com\r\nBEGIN:VALARM", output, StringComparison.Ordinal);
    }

    [Fact]
    public void One_occurrence_after_a_this_and_future_exception_is_based_on_that_exception()
    {
        string text = Text(
        [
            .. Event("range@example.org", "DTSTART:20260706T010000Z", "DTEND:20260706T020000Z", "RRULE:FREQ=WEEKLY", "SUMMARY:Before", "LOCATION:Old"),
            .. Event("range@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", "DTSTART:20260720T030000Z", "DTEND:20260720T040000Z", "SUMMARY:After", "LOCATION:New"),
        ]);
        CalendarTime occurrence = At("2026-08-03T01:00:00Z");

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "range@example.org", occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Only this" });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("RECURRENCE-ID:20260803T010000Z", added);
        Assert.Contains("DTSTART:20260803T030000Z", added);
        Assert.Contains("LOCATION:New", added);
        Assert.DoesNotContain(added, line => line.Contains("THISANDFUTURE", StringComparison.Ordinal));
        CalendarEventFields fields = Read(output, "range@example.org", occurrence).Fields;
        Assert.Equal(("Only this", "New", At("2026-08-03T03:00:00Z")), (fields.Summary, fields.Location, fields.Start));
        Assert.Equal("After", Read(output, "range@example.org", At("2026-08-10T01:00:00Z")).Fields.Summary);
    }

    [Fact]
    public void All_occurrences_edited_from_after_a_this_and_future_exception_also_change_that_exception()
    {
        string text = Text(
        [
            .. Event("range@example.org", "DTSTART:20260706T010000Z", "DTEND:20260706T020000Z", "RRULE:FREQ=WEEKLY", "SUMMARY:Before", "LOCATION:Old"),
            .. Event("range@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", "DTSTART:20260720T030000Z", "DTEND:20260720T040000Z", "SUMMARY:After", "LOCATION:New"),
        ]);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "range@example.org", At("2026-08-03T01:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Summary = "Everyone" });

        string output = Applied(result, update);
        Assert.Equal("Everyone", Read(output, "range@example.org", At("2026-07-13T01:00:00Z")).Fields.Summary);
        Assert.Equal("Everyone", Read(output, "range@example.org", At("2026-08-10T01:00:00Z")).Fields.Summary);
        Assert.Contains("RECURRENCE-ID;RANGE=THISANDFUTURE:20260720T010000Z", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-12-07T10:00:00Z", "move")]
    [InlineData("2026-12-07T10:00:00Z", "length")]
    [InlineData("2026-12-07T10:00:00Z", "next day")]
    [InlineData("2026-12-07T10:00:00Z", "move and rule")]
    [InlineData("2026-12-10T10:00:00Z", "move")]
    public void The_time_of_a_series_with_a_this_and_future_exception_cannot_change_for_all_occurrences(string occurrence, string change)
    {
        string text = DailyWithRange();
        CalendarEventSnapshot snapshot = Read(text, "daily@example.org", At(occurrence));
        Assert.True(snapshot.SeriesTimesLocked);

        (CalendarApplyResult result, _) = Edit(text, "daily@example.org", At(occurrence), CalendarEditScope.AllOccurrences, fields => change switch
        {
            "move" => fields with { Start = Later(fields.Start, 1), End = Later(fields.End, 1) },
            "length" => fields with { End = Later(fields.End, 0.5) },
            "next day" => fields with { Start = Later(fields.Start, 24), End = Later(fields.End, 24) },
            _ => fields with { Start = Later(fields.Start, 1), End = Later(fields.End, 1), Recurrence = fields.Recurrence! with { Interval = 2 } },
        });

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, result.Status);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData("2026-12-08T10:00:00Z", "time")]
    [InlineData("2026-12-08T10:00:00Z", "location")]
    [InlineData("2026-12-09T10:00:00Z", "location")]
    [InlineData("2026-12-11T10:00:00Z", "time")]
    [InlineData("2026-12-11T10:00:00Z", "location")]
    [InlineData("2026-12-11T10:00:00Z", "summary")]
    public void This_and_following_changes_nothing_in_a_series_with_a_this_and_future_exception(string occurrence, string change)
    {
        // 分割會去掉較早的範圍例外，剩下的部分回到 10:00；範圍在目標之後時也不跟著時間的改變移動
        string text = DailyWithRange();
        CalendarEventSnapshot snapshot = Read(text, "daily@example.org", At(occurrence));
        var update = new CalendarEventUpdate(
            "daily@example.org",
            snapshot.Occurrence,
            CalendarEditScope.ThisAndFollowing,
            snapshot.Fields,
            change switch
            {
                "time" => snapshot.Fields with { Start = Later(snapshot.Fields.Start, 1), End = Later(snapshot.Fields.End, 1) },
                "location" => snapshot.Fields with { Location = "Room 9" },
                _ => snapshot.Fields with { Summary = "Later" },
            },
            snapshot.SeriesStart);

        CalendarSplitResult result = CalendarEventEditor.Split(text, update, "rest@example.org", Context());

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, result.Status);
        Assert.Null(result.Original);
        Assert.Null(result.Remainder);
        Assert.False(Read(Weekly(), WeeklyUid, November9).SeriesTimesLocked);
    }

    [Theory]
    [InlineData("time")]
    [InlineData("length")]
    [InlineData("summary")]
    [InlineData("location")]
    [InlineData("transparency")]
    [InlineData("alarms")]
    public void Only_this_occurrence_cannot_change_the_occurrence_holding_a_this_and_future_exception(string change)
    {
        // 寫入的是範圍本身：時間與每個欄位都會帶到之後的發生
        string text = DailyWithRange();
        CalendarTime third = At("2026-12-09T10:00:00Z");
        CalendarEventSnapshot snapshot = Read(text, "daily@example.org", third);
        Assert.True(snapshot.ThisOccurrenceLocked);
        Assert.False(Read(text, "daily@example.org", At("2026-12-10T10:00:00Z")).ThisOccurrenceLocked);

        (CalendarApplyResult result, _) = Edit(text, "daily@example.org", third, CalendarEditScope.ThisOccurrence, fields => change switch
        {
            "time" => fields with { Start = Later(fields.Start, 1), End = Later(fields.End, 1) },
            "length" => fields with { End = Later(fields.End, 0.5) },
            "summary" => fields with { Summary = "Only this" },
            "location" => fields with { Location = "Room 9" },
            "transparency" => fields with { Transparency = CalendarTransparency.Free },
            _ => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-15))] },
        });

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, result.Status);
        Assert.Null(result.Text);
    }

    [Fact]
    public void Other_fields_of_the_occurrence_holding_a_this_and_future_exception_change_for_all_occurrences()
    {
        string text = DailyWithRange();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "daily@example.org", At("2026-12-09T10:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Location = "Room 9" });

        string output = Applied(result, update);
        Assert.All(Occurrences(output, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z"), occurrence => Assert.Equal("Room 9", occurrence.Location));
        Assert.Equal(DailyWalls(10, 10, 12, 12, 12, 12, 12), Walls(Occurrences(output, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z")));
    }

    [Fact]
    public void Only_this_occurrence_cannot_delete_the_occurrence_holding_a_this_and_future_exception_but_one_after_it_can()
    {
        string text = DailyWithRange();
        CalendarEventSnapshot third = Read(text, "daily@example.org", At("2026-12-09T10:00:00Z"));
        CalendarEventSnapshot fourth = Read(text, "daily@example.org", At("2026-12-10T10:00:00Z"));

        CalendarApplyResult refused = CalendarEventEditor.Delete(text, "daily@example.org", third.Occurrence, CalendarEditScope.ThisOccurrence, third.Fields, Context());
        CalendarApplyResult deleted = CalendarEventEditor.Delete(text, "daily@example.org", fourth.Occurrence, CalendarEditScope.ThisOccurrence, fourth.Fields, Context());

        Assert.Equal(CalendarApplyStatus.ScopeNotAvailable, refused.Status);
        Assert.Null(refused.Text);
        Assert.Equal(CalendarApplyStatus.Applied, deleted.Status);
        Assert.Equal(
            [W(2026, 12, 7, 10), W(2026, 12, 8, 10), W(2026, 12, 9, 12), W(2026, 12, 11, 12), W(2026, 12, 12, 12), W(2026, 12, 13, 12)],
            Walls(Occurrences(deleted.Text!, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z")));
    }

    [Theory]
    [InlineData("2026-12-08T10:00:00Z", new[] { 10 })]
    [InlineData("2026-12-09T10:00:00Z", new[] { 10, 10 })]
    [InlineData("2026-12-11T10:00:00Z", new[] { 10, 10, 12, 12 })]
    public void This_and_following_still_deletes_around_a_this_and_future_exception(string occurrence, int[] kept)
    {
        // 截止連同不早於它的範圍一起去掉，留下的發生維持原本顯示的時間
        string text = DailyWithRange();
        CalendarEventSnapshot snapshot = Read(text, "daily@example.org", At(occurrence));

        CalendarApplyResult result = CalendarEventEditor.Delete(text, "daily@example.org", snapshot.Occurrence, CalendarEditScope.ThisAndFollowing, snapshot.Fields, Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Equal(DailyWalls(kept), Walls(Occurrences(result.Text!, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z")));
    }

    [Fact]
    public void Other_fields_of_a_series_with_a_this_and_future_exception_still_change_for_all_occurrences()
    {
        string text = DailyWithRange();

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "daily@example.org", At("2026-12-07T10:00:00Z"), CalendarEditScope.AllOccurrences, fields => fields with { Location = "Room 9" });

        string output = Applied(result, update);
        Assert.Equal("Room 9", Read(output, "daily@example.org", At("2026-12-11T10:00:00Z")).Fields.Location);
        Assert.Equal(DailyWalls(10, 10, 12, 12, 12, 12, 12), Walls(Occurrences(output, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z")));
    }

    [Fact]
    public void Only_this_occurrence_after_a_this_and_future_exception_moves_from_the_time_it_shows()
    {
        string text = DailyWithRange();
        CalendarTime fourth = At("2026-12-10T10:00:00Z");
        Assert.Equal(At("2026-12-10T12:00:00Z"), Read(text, "daily@example.org", fourth).Fields.Start);

        (CalendarApplyResult result, CalendarEventUpdate update) = Edit(text, "daily@example.org", fourth, CalendarEditScope.ThisOccurrence, fields => fields with
        {
            Start = Later(fields.Start, 1),
            End = Later(fields.End, 1),
        });

        string output = Applied(result, update);
        List<string> added = Diff(text, output).Added;
        Assert.Contains("RECURRENCE-ID:20261210T100000Z", added);
        Assert.Contains("DTSTART:20261210T130000Z", added);
        Assert.DoesNotContain(added, line => line.Contains("THISANDFUTURE", StringComparison.Ordinal));
        Assert.Contains("RECURRENCE-ID;RANGE=THISANDFUTURE:20261209T100000Z\r\nDTSTART:20261209T120000Z\r\nDTEND:20261209T130000Z", output, StringComparison.Ordinal);
        Assert.Equal(At("2026-12-10T13:00:00Z"), Read(output, "daily@example.org", fourth).Fields.Start);
        Assert.Equal(DailyWalls(10, 10, 12, 13, 12, 12, 12), Walls(Occurrences(output, "2026-12-07T00:00:00Z", "2026-12-14T00:00:00Z")));
    }

    /// <summary>每天 10:00（UTC）的系列，從 2026-12-07 起共 7 次；第三次（12-09）起以 <c>THISANDFUTURE</c> 改到 12:00。</summary>
    private static string DailyWithRange() => Text(
    [
        .. Event("daily@example.org", "DTSTART:20261207T100000Z", "DTEND:20261207T110000Z", "RRULE:FREQ=DAILY;COUNT=7", "SUMMARY:Daily"),
        .. Event("daily@example.org", "RECURRENCE-ID;RANGE=THISANDFUTURE:20261209T100000Z", "DTSTART:20261209T120000Z", "DTEND:20261209T130000Z", "SUMMARY:Daily"),
    ]);

    /// <summary>從 2026-12-07 起每天一次的牆上時間（UTC），依序是那一天的時。</summary>
    private static List<DateTime> DailyWalls(params int[] hours) => [.. hours.Select((hour, index) => W(2026, 12, 7 + index, hour))];

    private static CalendarTime Later(CalendarTime time, double hours) => CalendarTime.At(time.Instant!.Value.AddHours(hours));

    private static Func<CalendarEventFields, CalendarEventFields> Change(string kind) => kind switch
    {
        "summary" => fields => fields with { Summary = "New title" },
        "location" => fields => fields with { Location = "Room 9" },
        "description" => fields => fields with { Description = "New notes" },
        "transparency" => fields => fields with { Transparency = CalendarTransparency.Free },
        "alarms" => fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromHours(-1))] },
        "guests" => fields => fields with { Guests = [.. fields.Guests, new CalendarAttendee(new InvitePerson("Carol", "carol@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.NeedsAction)] },
        "time" => fields => fields with { Start = CalendarTime.At(fields.Start.Instant!.Value.AddHours(1)), End = CalendarTime.At(fields.End.Instant!.Value.AddHours(1)) },
        _ => fields => fields with { Recurrence = fields.Recurrence! with { Weekdays = CalendarWeekdays.Monday | CalendarWeekdays.Wednesday } },
    };

    private static CalendarFieldKind KindOf(string kind) => kind switch
    {
        "summary" => CalendarFieldKind.Summary,
        "location" => CalendarFieldKind.Location,
        "description" => CalendarFieldKind.Description,
        "transparency" => CalendarFieldKind.Transparency,
        "alarms" => CalendarFieldKind.Alarms,
        "guests" => CalendarFieldKind.Guests,
        "time" => CalendarFieldKind.Time,
        _ => CalendarFieldKind.Recurrence,
    };

    private static void AssertValue(CalendarEventFields fields, string kind)
    {
        switch (kind)
        {
            case "summary":
                Assert.Equal("New title", fields.Summary);
                break;
            case "location":
                Assert.Equal("Room 9", fields.Location);
                break;
            case "description":
                Assert.Equal("New notes", fields.Description);
                break;
            case "transparency":
                Assert.Equal(CalendarTransparency.Free, fields.Transparency);
                break;
            case "alarms":
                Assert.Equal([new CalendarAlarm(TimeSpan.FromHours(-1))], fields.Alarms);
                break;
            case "guests":
                Assert.Contains(fields.Guests, guest => guest.Person.Address == "carol@example.net" && guest.Role == CalendarAttendeeRole.Optional);
                break;
            case "time":
                Assert.Equal(10, fields.Start.Instant!.Value.Hour);
                break;
            default:
                Assert.Equal(CalendarWeekdays.Monday | CalendarWeekdays.Wednesday, fields.Recurrence!.Weekdays);
                break;
        }
    }

    /// <summary>不能表示的內容、日曆的屬性與其他事件逐字保留在輸出中。</summary>
    private static void AssertKept(string text, string output)
    {
        Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", output, StringComparison.Ordinal));
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example Corp//Calendar//EN\r\nX-WR-CALNAME;x-Lower-Case=Mixed:Work\r\n" + string.Join("\r\n", NewYork) + "\r\n", output, StringComparison.Ordinal);
        string other = text[text.LastIndexOf("BEGIN:VEVENT", StringComparison.Ordinal)..];
        Assert.EndsWith(other, output, StringComparison.Ordinal);
    }
}
