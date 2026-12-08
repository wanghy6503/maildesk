using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Expansion;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 舊版用戶端的展開測試案例，以同樣的樣本與預期改寫：例外與 <c>EXDATE</c>、移動的例外、很久以前開始的系列、<c>THISANDFUTURE</c>、
/// 與視窗重疊的判斷、只寫日期的時間、下一次發生、時區（伺服器省略的 <c>VTIMEZONE</c>、過時或錯誤的定義、Windows 名稱、檔內定義的規則）、
/// 舊版的迭代上限所保護的情境，以及只針對一次的拒絕。
/// </summary>
public sealed class LegacyExpansionTests
{
    /// <summary>每週的系列，有一個 <c>EXDATE</c>、一個保持原位的例外，以及第一次的例外。</summary>
    private static readonly string[] WeeklyWithExceptions =
    [
        "BEGIN:VEVENT", "UID:9fda684c-373b-4f58-9fc7-6db9f06218b5", "SUMMARY:Test-Event", "RRULE:FREQ=WEEKLY;UNTIL=20160912T080000Z", "EXDATE:20160808T080000Z",
        "DTSTART;TZID=Europe/Berlin:20160725T100000", "DTEND;TZID=Europe/Berlin:20160725T110000", "DTSTAMP:20160728T122120Z", "END:VEVENT",
        "BEGIN:VEVENT", "UID:9fda684c-373b-4f58-9fc7-6db9f06218b5", "SUMMARY:Test-Event - Reccurence #2", "RECURRENCE-ID;TZID=Europe/Berlin:20160801T100000",
        "DTSTART;TZID=Europe/Berlin:20160801T100000", "DTEND;TZID=Europe/Berlin:20160801T110000", "DTSTAMP:20160728T115048Z", "END:VEVENT",
        "BEGIN:VEVENT", "UID:9fda684c-373b-4f58-9fc7-6db9f06218b5", "SUMMARY:Test-Event", "RECURRENCE-ID;TZID=Europe/Berlin:20160725T100000",
        "DTSTART;TZID=Europe/Berlin:20160725T100000", "DTEND;TZID=Europe/Berlin:20160725T113000", "DTSTAMP:20160728T122231Z", "END:VEVENT",
    ];

    /// <summary>四次的每週系列，第三次從星期二移到星期三（檔內有柏林的 <c>VTIMEZONE</c>）。</summary>
    private static readonly string[] ThirdMovedToWednesday =
    [
        "BEGIN:VTIMEZONE", "TZID:Europe/Berlin",
        "BEGIN:DAYLIGHT", "TZOFFSETFROM:+0100", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU", "DTSTART:19810329T020000", "TZOFFSETTO:+0200", "END:DAYLIGHT",
        "BEGIN:STANDARD", "TZOFFSETFROM:+0200", "RRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU", "DTSTART:19961027T030000", "TZOFFSETTO:+0100", "END:STANDARD",
        "END:VTIMEZONE",
        "BEGIN:VEVENT", "UID:99C096E7-0A03-48C2-B606-0BC558147842", "RRULE:FREQ=WEEKLY;INTERVAL=1;COUNT=4", "DTEND;TZID=Europe/Berlin:20170103T100000",
        "SUMMARY:test event", "DTSTART;TZID=Europe/Berlin:20170103T090000", "DTSTAMP:20170119T180700Z", "END:VEVENT",
        "BEGIN:VEVENT", "UID:99C096E7-0A03-48C2-B606-0BC558147842", "DTEND;TZID=Europe/Berlin:20170118T100000", "SUMMARY:test event",
        "DTSTART;TZID=Europe/Berlin:20170118T090000", "DTSTAMP:20170119T180706Z", "RECURRENCE-ID;TZID=Europe/Berlin:20170117T090000", "END:VEVENT",
    ];

    [Fact]
    public void An_exception_for_the_first_occurrence_is_shown_as_itself()
    {
        CalendarResourceExpansion expansion = Expand(WeeklyWithExceptions, "2016-07-24T00:00:00Z", "2016-07-26T00:00:00Z");

        CalendarOccurrence occurrence = Assert.Single(expansion.Occurrences);
        Assert.Equal(("Test-Event", true), (occurrence.Summary, occurrence.IsException));
        Assert.Equal(TimeSpan.FromMinutes(90), occurrence.EndsAt - occurrence.StartsAt);
    }

    [Fact]
    public void An_exception_that_keeps_its_slot_is_shown_in_place_of_that_occurrence()
    {
        CalendarResourceExpansion expansion = Expand(WeeklyWithExceptions, "2016-07-31T00:00:00Z", "2016-08-02T00:00:00Z");

        Assert.Equal(["Test-Event - Reccurence #2"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
    }

    [Fact]
    public void Nothing_is_shown_for_an_occurrence_an_exdate_removes()
    {
        Assert.Empty(Expand(WeeklyWithExceptions, "2016-08-07T00:00:00Z", "2016-08-10T00:00:00Z").Occurrences);
    }

    [Fact]
    public void A_moved_exception_is_placed_at_its_new_time_among_the_occurrences_of_the_series()
    {
        CalendarResourceExpansion expansion = Expand(ThirdMovedToWednesday, "2017-01-03T00:00:00Z", "2017-01-25T00:00:00Z");

        Assert.Equal([new(2017, 1, 3, 8, 0, 0), new(2017, 1, 10, 8, 0, 0), new(2017, 1, 18, 8, 0, 0), new(2017, 1, 24, 8, 0, 0)], Instants(expansion));
        Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.IsRecurring));
    }

    [Fact]
    public void A_moved_exception_is_found_in_a_window_that_holds_only_its_new_time()
    {
        CalendarResourceExpansion expansion = Expand(ThirdMovedToWednesday, "2017-01-18T00:00:00Z", "2017-01-19T00:00:00Z");

        CalendarOccurrence occurrence = Assert.Single(expansion.Occurrences);
        Assert.Equal(("test event", true), (occurrence.Summary, occurrence.IsException));
    }

    [Fact]
    public void Expansion_goes_on_past_an_occurrence_moved_beyond_the_window()
    {
        string[] firstMovedToMarch = [.. ThirdMovedToWednesday.Select(line => line switch
        {
            "RECURRENCE-ID;TZID=Europe/Berlin:20170117T090000" => "RECURRENCE-ID;TZID=Europe/Berlin:20170103T090000",
            "DTSTART;TZID=Europe/Berlin:20170118T090000" => "DTSTART;TZID=Europe/Berlin:20170301T090000",
            "DTEND;TZID=Europe/Berlin:20170118T100000" => "DTEND;TZID=Europe/Berlin:20170301T100000",
            _ => line,
        })];

        CalendarResourceExpansion expansion = Expand(firstMovedToMarch, "2017-01-09T00:00:00Z", "2017-01-25T00:00:00Z");

        Assert.Equal([new(2017, 1, 10, 8, 0, 0), new(2017, 1, 17, 8, 0, 0), new(2017, 1, 24, 8, 0, 0)], Instants(expansion));
    }

    /// <summary>
    /// 舊版以迭代次數的上限截斷沒有結束的系列；這裡的上限是一個系列在一個視窗中最多 2,000 次，標示為只有一部分，同一個資源中的其他事件照常出現。
    /// </summary>
    [Fact]
    public void An_endless_series_is_cut_at_the_occurrence_limit_while_a_single_event_beside_it_still_shows()
    {
        string[] openEnded =
        [
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:20170323", "DTEND;VALUE=DATE:20170324", "RRULE:FREQ=WEEKLY;BYDAY=TH", "DTSTAMP:20170323T230627Z",
            "UID:qdm32vss2jugkokaf9ja69pjs0@google.com", "SUMMARY:", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART:20170322T180000Z", "DTEND:20170322T200000Z", "DTSTAMP:20170323T230627Z",
            "UID:0ir2mhbf4i7m882oo4r3a23i80@google.com", "SUMMARY:test recurring", "END:VEVENT",
        ];

        CalendarResourceExpansion expansion = Expand(openEnded, "2017-01-01T00:00:00Z", "3000-01-01T00:00:00Z");

        Assert.Equal(2_000, expansion.Occurrences.Count(occurrence => occurrence.IsRecurring));
        Assert.Equal(CalendarExpansion.Partial, expansion.Series["qdm32vss2jugkokaf9ja69pjs0@google.com"]);
        Assert.Equal(["test recurring"], expansion.Occurrences.Where(occurrence => !occurrence.IsRecurring).Select(occurrence => occurrence.Summary));
        Assert.Equal(CalendarExpansion.Complete, expansion.Series["0ir2mhbf4i7m882oo4r3a23i80@google.com"]);
    }

    private static string[] OldSeries(string rule, string end = "20180305T100000Z", params string[] extra) =>
    [
        "BEGIN:VEVENT", "UID:old-series@example.com", "DTSTAMP:20180301T000000Z", "DTSTART:20180305T090000Z", $"DTEND:{end}", $"RRULE:{rule}", "SUMMARY:Old series", "END:VEVENT",
        .. extra,
    ];

    [Fact]
    public void A_series_that_began_years_ago_and_takes_several_steps_a_week_reaches_the_window()
    {
        CalendarResourceExpansion expansion = Expand(OldSeries("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR"), "2026-11-09T00:00:00Z", "2026-11-14T00:00:00Z");

        Assert.Equal(On(2026, 11, 9, 9, 10, 11, 12, 13), Instants(expansion));
    }

    [Fact]
    public void A_slot_that_starts_before_the_window_and_runs_into_it_is_included()
    {
        CalendarResourceExpansion expansion = Expand(OldSeries("FREQ=WEEKLY", "20180308T090000Z"), "2026-11-11T00:00:00Z", "2026-11-11T23:59:59Z");

        Assert.Equal([new DateTime(2026, 11, 9, 9, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void An_occurrence_moved_from_years_back_into_the_window_is_placed_there()
    {
        CalendarResourceExpansion expansion = Expand(
            OldSeries("FREQ=WEEKLY", "20180305T100000Z", "BEGIN:VEVENT", "UID:old-series@example.com", "DTSTAMP:20180301T000000Z", "RECURRENCE-ID:20180312T090000Z", "DTSTART:20261111T150000Z", "DTEND:20261111T160000Z", "SUMMARY:Moved a long way", "END:VEVENT"),
            "2026-11-11T00:00:00Z",
            "2026-11-11T23:59:59Z");

        Assert.Equal([new DateTime(2026, 11, 11, 15, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void A_thisandfuture_exception_from_years_back_shifts_the_later_slots()
    {
        CalendarResourceExpansion expansion = Expand(
            OldSeries("FREQ=WEEKLY", "20180305T100000Z", "BEGIN:VEVENT", "UID:old-series@example.com", "DTSTAMP:20180301T000000Z", "RECURRENCE-ID;RANGE=THISANDFUTURE:20180312T090000Z", "DTSTART:20180314T090000Z", "DTEND:20180314T100000Z", "SUMMARY:Wednesdays from now on", "END:VEVENT"),
            "2026-11-11T00:00:00Z",
            "2026-11-11T23:59:59Z");

        CalendarOccurrence occurrence = Assert.Single(expansion.Occurrences);
        Assert.Equal((new DateTime(2026, 11, 11, 9, 0, 0), "Wednesdays from now on"), (occurrence.StartsAt.UtcDateTime, occurrence.Summary));
    }

    /// <summary>浮動與全天的事件在 2018 年 5 月 2 日前後；以芝加哥的本機時區，那一天的視窗中有 3 到 8。</summary>
    [Fact]
    public void Every_event_that_overlaps_the_window_however_little_is_included()
    {
        string[][] events =
        [
            ["1", "DTSTART;VALUE=DATE:20180501", "DTEND;VALUE=DATE:20180502"],
            ["2", "DTSTART:20180503T090000", "DTEND:20180503T100000"],
            ["3", "DTSTART:20180502T090000", "DTEND:20180502T100000"],
            ["4", "DTSTART:20180501T200000", "DTEND:20180502T143000"],
            ["5", "DTSTART:20180502T220000", "DTEND:20180503T020000"],
            ["6", "DTSTART;VALUE=DATE:20180430", "DTEND;VALUE=DATE:20180505"],
            ["7", "DTSTART:20180502T160000", "DTEND:20180502T170000"],
            ["8", "DTSTART:20180430T110000", "DTEND:20180430T120000", "RRULE:FREQ=DAILY;COUNT=5"],
            ["9", "DTSTART:20180430T090000", "DTEND:20180430T100000", "RRULE:FREQ=WEEKLY;COUNT=4;BYDAY=MO,TU,TH,FR"],
            ["10", "DTSTART;VALUE=DATE:20180503", "DTEND;VALUE=DATE:20180504"],
        ];
        string[] lines = [.. events.SelectMany(item => (string[])["BEGIN:VEVENT", $"UID:{item[0]}", .. item[1..], "DTSTAMP:20180518T165619Z", "END:VEVENT"])];

        CalendarResourceExpansion expansion = Expand(lines, "2018-05-02T05:00:00Z", "2018-05-03T05:00:00Z", "America/Chicago");

        Assert.Equal(["3", "4", "5", "6", "7"], expansion.Occurrences.Where(occurrence => !occurrence.IsRecurring).Select(occurrence => occurrence.Uid).Order());
        Assert.Equal(["8"], expansion.Occurrences.Where(occurrence => occurrence.IsRecurring).Select(occurrence => occurrence.Uid));
    }

    [Fact]
    public void A_date_written_without_value_date_is_read_as_a_date()
    {
        string[][] events =
        [
            ["Wrong dates #1", "DTSTART;TZID=America/Chicago:20170325", "DTEND;TZID=America/Chicago:20170326"],
            ["Valid dates #1", "DTSTART;TZID=America/Chicago:20170624T073000", "DTEND;TZID=America/Chicago:20170624T130000"],
            ["Wrong dates #3", "DTSTART;TZID=America/Chicago:20170702", "DTEND;TZID=America/Chicago:20170703"],
            ["Valid dates #2", "DTSTART;TZID=America/Chicago:20160826T190000", "DTEND;TZID=America/Chicago:20160826T213000"],
        ];
        string[] lines = [.. events.SelectMany((item, index) => (string[])["BEGIN:VEVENT", $"UID:invalid-{index}", $"SUMMARY:{item[0]}", .. item[1..], "DTSTAMP:20170202T143211Z", "END:VEVENT"])];

        CalendarResourceExpansion expansion = Expand(lines, "2016-01-01T00:00:00Z", "2018-01-01T00:00:00Z");

        Assert.Equal(["Valid dates #1", "Valid dates #2", "Wrong dates #1", "Wrong dates #3"], expansion.Occurrences.Select(occurrence => occurrence.Summary).Order());
        Assert.True(expansion.Occurrences.Single(occurrence => occurrence.Summary == "Wrong dates #1").IsAllDay);
    }

    /// <summary>美東時間與 UTC 的系列，邀請中的每週五 14 點（UTC）；現在是 2026 年 10 月 4 日（星期日）中午。</summary>
    private static readonly DateTimeOffset Now = At("2026-10-04T12:00:00Z");

    private static string Invitation(params string[] lines) =>
        Text(["METHOD:REQUEST", "BEGIN:VEVENT", "UID:series@example.com", .. lines, "SUMMARY:Standup", "DTSTAMP:20260101T000000Z", "END:VEVENT"]);

    private static readonly string WeeklyInvitation = Invitation("DTSTART:20260731T140000Z", "DTEND:20260731T143000Z", "RRULE:FREQ=WEEKLY;BYDAY=FR");

    private static CalendarOccurrence? Upcoming(string text, DateTimeOffset now) =>
        CalendarResourceExpander.Upcoming(Resource(text), now, Utc, TestContext.Current.CancellationToken);

    [Fact]
    public void The_upcoming_occurrence_of_a_single_event_is_the_event_itself_whether_ahead_or_behind()
    {
        CalendarOccurrence ahead = Upcoming(Invitation("DTSTART:20261105T140000Z", "DTEND:20261105T150000Z"), Now)!;
        CalendarOccurrence behind = Upcoming(Invitation("DTSTART:20260105T140000Z", "DTEND:20260105T150000Z"), Now)!;

        Assert.Equal((At("2026-11-05T14:00:00Z"), (CalendarTime?)null), (ahead.StartsAt, ahead.RecurrenceId));
        Assert.Equal(At("2026-01-05T14:00:00Z"), behind.StartsAt);
    }

    [Fact]
    public void The_upcoming_occurrence_of_a_series_that_began_months_ago_is_its_next_one()
    {
        CalendarOccurrence next = Upcoming(WeeklyInvitation, Now)!;

        Assert.Equal((At("2026-10-09T14:00:00Z"), At("2026-10-09T14:30:00Z")), (next.StartsAt, next.EndsAt));
        Assert.Equal(CalendarTime.At(At("2026-10-09T14:00:00Z")), next.RecurrenceId);
        Assert.False(next.IsAllDay);
    }

    [Fact]
    public void The_upcoming_occurrence_is_the_one_in_progress_when_there_is_one()
    {
        Assert.Equal(At("2026-10-09T14:00:00Z"), Upcoming(WeeklyInvitation, At("2026-10-09T14:10:00Z"))!.StartsAt);
    }

    [Fact]
    public void The_upcoming_occurrence_skips_an_occurrence_the_series_excludes()
    {
        string skipped = WeeklyInvitation.Replace("RRULE:", "EXDATE:20261009T140000Z\r\nRRULE:", StringComparison.Ordinal);

        Assert.Equal(At("2026-10-16T14:00:00Z"), Upcoming(skipped, Now)!.StartsAt);
    }

    private static string WithMoved(string start, string end) => WeeklyInvitation.Replace(
        "END:VEVENT",
        string.Join("\r\n", "END:VEVENT", "BEGIN:VEVENT", "UID:series@example.com", "RECURRENCE-ID:20261009T140000Z", $"DTSTART:{start}", $"DTEND:{end}", "SUMMARY:Standup (moved)", "DTSTAMP:20260101T000000Z", "END:VEVENT"),
        StringComparison.Ordinal);

    [Fact]
    public void The_upcoming_occurrence_takes_a_moved_occurrence_at_its_new_time_named_by_its_original_one()
    {
        CalendarOccurrence next = Upcoming(WithMoved("20261008T090000Z", "20261008T093000Z"), Now)!;

        Assert.Equal((At("2026-10-08T09:00:00Z"), CalendarTime.At(At("2026-10-09T14:00:00Z"))), (next.StartsAt, next.RecurrenceId!.Value));
    }

    [Fact]
    public void An_occurrence_moved_later_does_not_jump_the_queue()
    {
        Assert.Equal(At("2026-10-16T14:00:00Z"), Upcoming(WithMoved("20261020T140000Z", "20261020T143000Z"), Now)!.StartsAt);
    }

    [Fact]
    public void There_is_no_upcoming_occurrence_once_a_series_is_over()
    {
        Assert.Null(Upcoming(WeeklyInvitation.Replace("RRULE:FREQ=WEEKLY;BYDAY=FR", "RRULE:FREQ=WEEKLY;BYDAY=FR;COUNT=3", StringComparison.Ordinal), Now));
    }

    [Fact]
    public void The_upcoming_occurrence_of_an_all_day_series_stays_on_dates()
    {
        CalendarOccurrence next = Upcoming(Invitation("DTSTART;VALUE=DATE:20260731", "DTEND;VALUE=DATE:20260801", "RRULE:FREQ=WEEKLY;BYDAY=FR"), Now)!;

        Assert.True(next.IsAllDay);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 10, 9)), next.RecurrenceId);
    }

    /// <summary>
    /// 墨西哥在 2022 年廢除日光節約時間：檔內過時的 <c>VTIMEZONE</c> 會把 2026 年 7 月的 12 點讀成 17:00Z，時區資料庫讀成 18:00Z。
    /// </summary>
    private static readonly string[] StaleMexicoSeries =
    [
        .. StaleMexicoCity,
        .. Event("zone-test@example.com", "DTSTART;TZID=America/Mexico_City:20260701T120000", "DTEND;TZID=America/Mexico_City:20260701T130000", "SUMMARY:Planning", "RRULE:FREQ=WEEKLY;COUNT=4"),
        .. Event("zone-test@example.com", "RECURRENCE-ID;TZID=America/Mexico_City:20260708T120000", "DTSTART;TZID=America/Mexico_City:20260708T150000", "DTEND;TZID=America/Mexico_City:20260708T160000", "SUMMARY:Planning, moved"),
    ];

    [Fact]
    public void A_zoned_series_is_placed_where_the_zone_database_reads_it_whatever_a_stale_definition_says()
    {
        CalendarResourceExpansion expansion = Expand(StaleMexicoSeries, "2026-07-01T00:00:00Z", "2026-08-01T00:00:00Z");

        Assert.Equal([new(2026, 7, 1, 18, 0, 0), new(2026, 7, 8, 21, 0, 0), new(2026, 7, 15, 18, 0, 0), new(2026, 7, 22, 18, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void An_inline_exception_is_drawn_once()
    {
        CalendarResourceExpansion expansion = Expand(StaleMexicoSeries, "2026-07-01T00:00:00Z", "2026-08-01T00:00:00Z");

        Assert.Equal(["Planning", "Planning, moved", "Planning", "Planning"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
    }

    [Fact]
    public void An_exception_moved_in_from_outside_the_window_is_drawn_as_the_exception_not_the_series()
    {
        CalendarResourceExpansion expansion = Expand(StaleMexicoSeries, "2026-07-08T20:30:00Z", "2026-07-08T21:30:00Z");

        Assert.Equal(["Planning, moved"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
    }

    /// <summary>檔案先列出時區（含它自己的每年規則），事件本身是每天的規則；舊版曾經讀到時區的規則。</summary>
    private static string[] AfterAZoneWithItsOwnRule(params string[] lines) =>
    [
        "BEGIN:VTIMEZONE", "TZID:America/Indiana/Indianapolis",
        "BEGIN:DAYLIGHT", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0400", "TZNAME:EDT", "DTSTART:19700308T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", "END:DAYLIGHT",
        "END:VTIMEZONE",
        .. Event("series@example.com", ["DTSTART:20220308T130000Z", "DTEND:20220308T132000Z", "SUMMARY:Standup", .. lines]),
    ];

    [Fact]
    public void The_rule_of_the_event_is_expanded_not_the_rule_of_a_zone_before_it()
    {
        CalendarResourceExpansion daily = Expand(AfterAZoneWithItsOwnRule("RRULE:FREQ=DAILY"), "2026-08-24T00:00:00Z", "2026-08-28T00:00:00Z");
        CalendarResourceExpansion single = Expand(AfterAZoneWithItsOwnRule(), "2022-03-01T00:00:00Z", "2030-01-01T00:00:00Z");

        Assert.Equal(On(2026, 8, 13, 24, 25, 26, 27), Instants(daily));
        CalendarOccurrence occurrence = Assert.Single(single.Occurrences);
        Assert.False(occurrence.IsRecurring);
    }

    [Fact]
    public void A_series_reaches_a_window_years_after_it_began_whatever_its_frequency()
    {
        CalendarResourceExpansion weekly = Expand(AfterAZoneWithItsOwnRule("RRULE:FREQ=WEEKLY;BYDAY=TU"), "2026-08-24T00:00:00Z", "2026-08-31T00:00:00Z");
        CalendarResourceExpansion weekdays = Expand(AfterAZoneWithItsOwnRule("RRULE:FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR"), "2026-08-24T00:00:00Z", "2026-08-29T00:00:00Z");
        CalendarResourceExpansion monthly = Expand(
            Event("monthly@example.com", "DTSTART:19820309T130000Z", "RRULE:FREQ=MONTHLY;BYDAY=MO,WE"),
            "2026-08-01T00:00:00Z",
            "2026-09-01T00:00:00Z");

        Assert.Equal([new DateTime(2026, 8, 25, 13, 0, 0)], Instants(weekly));
        Assert.Equal(On(2026, 8, 13, 24, 25, 26, 27, 28), Instants(weekdays));
        Assert.Equal(On(2026, 8, 13, 3, 5, 10, 12, 17, 19, 24, 26, 31), Instants(monthly));
        Assert.All([weekly, weekdays, monthly], expansion => Assert.Equal(CalendarExpansion.Complete, Flag(expansion)));
    }

    /// <summary>從 1470 年起每天一次，走到 2026 年超過 200,000 次；每三天一次時只要三分之一，可以走到。</summary>
    [Fact]
    public void An_interval_stretches_how_far_each_step_reaches()
    {
        CalendarResourceExpansion daily = Expand(Event("old@example.com", "DTSTART:14700101T090000Z", "RRULE:FREQ=DAILY"), "2026-08-01T00:00:00Z", "2026-08-07T00:00:00Z");
        CalendarResourceExpansion everyThird = Expand(Event("old@example.com", "DTSTART:14700101T090000Z", "RRULE:FREQ=DAILY;INTERVAL=3"), "2026-08-01T00:00:00Z", "2026-08-07T00:00:00Z");

        Assert.Equal((CalendarExpansion.Partial, 0), (Flag(daily), daily.Occurrences.Count));
        Assert.Equal(CalendarExpansion.Complete, Flag(everyThird));
        Assert.Equal(2, everyThird.Occurrences.Count);
    }

    [Fact]
    public void A_frequency_fine_enough_to_be_abusive_is_capped_rather_than_spinning()
    {
        CalendarResourceExpansion expansion = Expand(AfterAZoneWithItsOwnRule("RRULE:FREQ=SECONDLY"), "2022-03-08T00:00:00Z", "2026-08-28T00:00:00Z");

        Assert.Equal(CalendarExpansion.FirstOnly, Flag(expansion));
        Assert.Equal([new DateTime(2022, 3, 8, 13, 0, 0)], Instants(expansion));
    }

    /// <summary>伺服器省略了 <c>VTIMEZONE</c>（IANA 名稱）：維也納 9 月 17 日的 17 點是 15:00Z；10 月底之後是標準時間。</summary>
    private static readonly string[] ViennaWithoutZone =
    [
        .. Event("vienna-series@example.com", "DTSTART;TZID=Europe/Vienna:20260903T170000", "DTEND;TZID=Europe/Vienna:20260903T173000", "RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=TH", "EXDATE;TZID=Europe/Vienna:20261001T170000", "SUMMARY:management sync", "SEQUENCE:2"),
        .. Event("vienna-series@example.com", "RECURRENCE-ID;TZID=Europe/Vienna:20260917T170000", "DTSTART;TZID=Europe/Vienna:20260924T170000", "DTEND;TZID=Europe/Vienna:20260924T173000", "SUMMARY:management sync", "SEQUENCE:2"),
    ];

    [Fact]
    public void A_series_whose_zone_definition_the_server_omitted_is_read_in_that_zone_with_its_exdate_and_exception()
    {
        CalendarResourceExpansion expansion = Expand(ViennaWithoutZone, "2026-09-01T00:00:00Z", "2026-11-01T00:00:00Z");

        Assert.Equal([new(2026, 9, 3, 15, 0, 0), new(2026, 9, 24, 15, 0, 0), new(2026, 10, 15, 15, 0, 0), new(2026, 10, 29, 16, 0, 0)], Instants(expansion));
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 9, 17, 17, 0, 0, TimeSpan.FromHours(2))), expansion.Occurrences[1].RecurrenceId);
    }

    [Fact]
    public void A_zone_the_database_knows_is_read_through_the_database_not_through_a_definition_that_disagrees()
    {
        string[] wrongOffset = ["BEGIN:VTIMEZONE", "TZID:Europe/Vienna", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0500", "TZOFFSETTO:+0500", "END:STANDARD", "END:VTIMEZONE", .. ViennaWithoutZone];

        Assert.Equal(Instants(Expand(ViennaWithoutZone, "2026-09-01T00:00:00Z", "2026-11-01T00:00:00Z")), Instants(Expand(wrongOffset, "2026-09-01T00:00:00Z", "2026-11-01T00:00:00Z")));
    }

    /// <summary>以檔內定義的時區（資料庫不認得的名稱）寫的系列，依定義中每年的規則換算任何一年的發生。</summary>
    private static string[] DefinedZone(string name, string daylightStart, string daylightRule, string standardStart, string standardRule, string standard, string daylight) =>
    [
        "BEGIN:VTIMEZONE", $"TZID:{name}",
        "BEGIN:DAYLIGHT", $"TZOFFSETFROM:{standard}", $"TZOFFSETTO:{daylight}", $"DTSTART:{daylightStart}", $"RRULE:{daylightRule}", "END:DAYLIGHT",
        "BEGIN:STANDARD", $"TZOFFSETFROM:{daylight}", $"TZOFFSETTO:{standard}", $"DTSTART:{standardStart}", $"RRULE:{standardRule}", "END:STANDARD",
        "END:VTIMEZONE",
    ];

    private static readonly string[] CentralRules = DefinedZone("Office Central", "19700308T020000", "FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", "19701101T020000", "FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "-0600", "-0500");

    [Fact]
    public void A_summer_occurrence_of_a_series_created_in_winter_is_read_at_the_hour_its_zone_means()
    {
        CalendarResourceExpansion expansion = Expand(
            [.. CentralRules, .. Event("standup@example.com", "DTSTART;TZID=Office Central:20240115T090000", "DTEND;TZID=Office Central:20240115T100000", "RRULE:FREQ=WEEKLY")],
            "2024-07-15T00:00:00Z",
            "2024-07-16T00:00:00Z");

        Assert.Equal([new DateTime(2024, 7, 15, 14, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void A_berlin_series_returns_to_standard_time_on_the_last_sunday_of_october_in_a_later_year()
    {
        string[] berlin = DefinedZone("Office Berlin", "19700329T020000", "FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU", "19701025T030000", "FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU", "+0100", "+0200");

        CalendarResourceExpansion expansion = Expand(
            [.. berlin, .. Event("standup@example.com", "DTSTART;TZID=Office Berlin:20230717T090000", "DTEND;TZID=Office Berlin:20230717T100000", "RRULE:FREQ=WEEKLY")],
            "2024-10-20T00:00:00Z",
            "2024-10-29T00:00:00Z");

        Assert.Equal([new(2024, 10, 21, 7, 0, 0), new(2024, 10, 28, 8, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void A_february_meeting_is_read_through_a_zone_whose_file_also_has_a_july_meeting()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. CentralRules,
                .. Event("july@example.com", "DTSTART;TZID=Office Central:20240715T090000", "DTEND;TZID=Office Central:20240715T100000"),
                .. Event("february@example.com", "DTSTART;TZID=Office Central:20240215T090000", "DTEND;TZID=Office Central:20240215T100000"),
            ],
            "2024-01-01T00:00:00Z",
            "2025-01-01T00:00:00Z");

        Assert.Equal([new(2024, 2, 15, 15, 0, 0), new(2024, 7, 15, 14, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void A_windows_named_time_whose_zone_definition_the_server_omitted_is_read_at_the_instant_it_means()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("berlin@example.com", "DTSTART;TZID=W. Europe Standard Time:20240115T160000", "DTEND;TZID=W. Europe Standard Time:20240115T170000", "SUMMARY:Berlin"),
            "2024-01-15T00:00:00Z",
            "2024-01-16T00:00:00Z",
            "America/Chicago");

        Assert.Equal([new DateTime(2024, 1, 15, 15, 0, 0)], Instants(expansion));
    }

    [Fact]
    public void Only_the_occurrence_whose_exception_says_so_is_declined()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Event("uid@example.com", "DTSTART:20260310T140000Z", "DTEND:20260310T150000Z", "RRULE:FREQ=WEEKLY;COUNT=3", "SUMMARY:Planning", "ORGANIZER:mailto:ada@example.com", "ATTENDEE;PARTSTAT=ACCEPTED:mailto:me@example.com"),
                .. Event("uid@example.com", "RECURRENCE-ID:20260317T140000Z", "DTSTART:20260317T140000Z", "DTEND:20260317T150000Z", "SUMMARY:Planning", "ORGANIZER:mailto:ada@example.com", "ATTENDEE;PARTSTAT=DECLINED:mailto:me@example.com"),
            ],
            "2026-03-09T00:00:00Z",
            "2026-03-26T00:00:00Z");

        Assert.Equal([false, true, false], expansion.Occurrences.Select(occurrence => occurrence.MyParticipation == InviteParticipation.Declined));
    }
}
