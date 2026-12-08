using Ical.Net.CalendarComponents;
using Ical.Net.Evaluation;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.ICalendar;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 展開的規則：<c>EXDATE</c>、<c>RDATE</c>、例外（原地、移出與移進視窗、不在系列中的、重複的）、<c>THISANDFUTURE</c>（含依序套用）、
/// 取消的發生、全天與浮動、日光節約時間、檔內自訂的時區、一個資源中的多個系列、只有例外的資源，以及無法解讀的資源。
/// </summary>
public sealed class RecurrenceExpansionTests
{
    /// <summary>台北（沒有日光節約時間）每週一早上 9 點、一小時、四次：12 月 7、14、21、28 日。</summary>
    private static string[] Weekly(params string[] lines) =>
        Event("weekly@example.com", ["DTSTART;TZID=Asia/Taipei:20261207T090000", "DTEND;TZID=Asia/Taipei:20261207T100000", "RRULE:FREQ=WEEKLY;COUNT=4", "SUMMARY:Weekly", .. lines]);

    private static string[] Exception(string recurrenceId, params string[] lines) =>
        Event("weekly@example.com", [recurrenceId, .. lines]);

    [Fact]
    public void An_exdate_removes_its_occurrence_whether_written_in_the_zone_or_in_utc()
    {
        CalendarResourceExpansion zoned = Expand(Weekly("EXDATE;TZID=Asia/Taipei:20261214T090000"), "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z");
        CalendarResourceExpansion utc = Expand(Weekly("EXDATE:20261214T010000Z"), "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z");

        Assert.Equal(On(2026, 12, 9, 7, 21, 28), Starts(zoned));
        Assert.Equal(On(2026, 12, 9, 7, 21, 28), Starts(utc));
    }

    [Fact]
    public void A_date_only_exdate_removes_every_occurrence_of_a_timed_series_on_that_day()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("twice@example.com", "DTSTART:20261207T090000Z", "RRULE:FREQ=DAILY;BYHOUR=9,17;COUNT=6", "EXDATE;VALUE=DATE:20261208"),
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal([new(2026, 12, 7, 9, 0, 0), new(2026, 12, 7, 17, 0, 0), new(2026, 12, 9, 9, 0, 0), new(2026, 12, 9, 17, 0, 0)], Starts(expansion));
    }

    [Fact]
    public void Rdates_add_occurrences_in_their_own_zone_with_their_own_length_and_a_repeated_one_appears_once()
    {
        CalendarResourceExpansion expansion = Expand(
            Event(
                "weekly@example.com",
                "DTSTART;TZID=Asia/Taipei:20261207T090000",
                "DTEND;TZID=Asia/Taipei:20261207T100000",
                "RRULE:FREQ=WEEKLY;COUNT=2",
                "RDATE;TZID=Europe/London:20261210T070000",
                "RDATE;TZID=Asia/Taipei:20261214T090000",
                "RDATE;VALUE=PERIOD:20261220T010000Z/20261220T040000Z",
                "RDATE;VALUE=DATE:20261225"),
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal(
            [new(2026, 12, 7, 1, 0, 0), new(2026, 12, 10, 7, 0, 0), new(2026, 12, 14, 1, 0, 0), new(2026, 12, 20, 1, 0, 0), new(2026, 12, 25, 1, 0, 0)],
            Instants(expansion));
        Assert.Equal(TimeSpan.FromHours(3), expansion.Occurrences[3].EndsAt - expansion.Occurrences[3].StartsAt);
        Assert.Equal(TimeSpan.FromHours(1), expansion.Occurrences[1].EndsAt - expansion.Occurrences[1].StartsAt);
        Assert.Equal(new DateTime(2026, 12, 25, 9, 0, 0), Wall(expansion.Occurrences[4].Start));
    }

    [Fact]
    public void An_exception_in_place_replaces_the_occurrence_with_its_own_content()
    {
        CalendarResourceExpansion expansion = Expand(
            [.. Weekly(), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T090000", "DTEND;TZID=Asia/Taipei:20261214T100000", "SUMMARY:Changed", "LOCATION:Room 7")],
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal(["Weekly", "Changed", "Weekly", "Weekly"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
        CalendarOccurrence changed = expansion.Occurrences[1];
        Assert.True(changed.IsException);
        Assert.Equal("Room 7", changed.Location);
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(8))), changed.RecurrenceId);
        Assert.False(expansion.Occurrences[0].IsException);
    }

    [Fact]
    public void A_moved_exception_leaves_its_slot_and_appears_only_in_a_window_that_holds_its_new_time()
    {
        string[] moved = [.. Weekly(), .. Exception("RECURRENCE-ID:20261214T010000Z", "DTSTART;TZID=Asia/Taipei:20270120T150000", "DTEND;TZID=Asia/Taipei:20270120T160000", "SUMMARY:Moved far")];

        CalendarResourceExpansion december = Expand(moved, "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z");
        CalendarResourceExpansion january = Expand(moved, "2027-01-15T00:00:00Z", "2027-01-25T00:00:00Z");

        Assert.Equal(On(2026, 12, 9, 7, 21, 28), Starts(december));
        CalendarOccurrence occurrence = Assert.Single(january.Occurrences);
        Assert.Equal(("Moved far", new DateTime(2027, 1, 20, 15, 0, 0)), (occurrence.Summary, Wall(occurrence.Start)));
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(8))), occurrence.RecurrenceId);
    }

    [Fact]
    public void An_exception_whose_slot_is_not_in_the_series_does_not_appear()
    {
        CalendarResourceExpansion expansion = Expand(
            [.. Weekly(), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261215T090000", "DTSTART;TZID=Asia/Taipei:20261216T090000", "SUMMARY:Stale"), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20270104T090000", "DTSTART;TZID=Asia/Taipei:20261230T090000", "SUMMARY:After the end")],
            "2026-12-01T00:00:00Z",
            "2027-02-01T00:00:00Z");

        Assert.Equal(On(2026, 12, 9, 7, 14, 21, 28), Starts(expansion));
        Assert.DoesNotContain(expansion.Occurrences, occurrence => occurrence.IsException);
    }

    [Fact]
    public void Of_two_exceptions_for_one_occurrence_the_higher_sequence_wins_and_then_the_later_one()
    {
        string[] bySequence = [.. Weekly(), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "SEQUENCE:2", "DTSTART;TZID=Asia/Taipei:20261214T090000", "SUMMARY:Newer"), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "SEQUENCE:1", "DTSTART;TZID=Asia/Taipei:20261214T090000", "SUMMARY:Older")];
        string[] byOrder = [.. Weekly(), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T090000", "SUMMARY:First"), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T090000", "SUMMARY:Second")];

        Assert.Equal("Newer", Expand(bySequence, "2026-12-13T00:00:00Z", "2026-12-15T00:00:00Z").Occurrences.Single().Summary);
        Assert.Equal("Second", Expand(byOrder, "2026-12-13T00:00:00Z", "2026-12-15T00:00:00Z").Occurrences.Single().Summary);
    }

    [Fact]
    public void A_cancelled_exception_is_an_occurrence_marked_cancelled()
    {
        CalendarResourceExpansion expansion = Expand(
            [.. Weekly(), .. Exception("RECURRENCE-ID;TZID=Asia/Taipei:20261221T090000", "DTSTART;TZID=Asia/Taipei:20261221T090000", "SUMMARY:Weekly", "STATUS:CANCELLED")],
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal(
            [CalendarEventStatus.Confirmed, CalendarEventStatus.Confirmed, CalendarEventStatus.Cancelled, CalendarEventStatus.Confirmed],
            expansion.Occurrences.Select(occurrence => occurrence.Status));
        Assert.True(expansion.Occurrences[2].IsException);
    }

    /// <summary>每週一 9 點、一小時、六次（UTC）：12 月 7、14、21、28 日，1 月 4、11 日。</summary>
    private static string[] Mondays(params string[] lines) =>
        Event("mondays@example.com", ["DTSTART:20261207T090000Z", "DTEND:20261207T100000Z", "RRULE:FREQ=WEEKLY;COUNT=6", "SUMMARY:Standup", .. lines]);

    private static string[] Future(string recurrenceId, params string[] lines) =>
        Event("mondays@example.com", [$"RECURRENCE-ID;RANGE=THISANDFUTURE:{recurrenceId}", .. lines]);

    [Fact]
    public void A_thisandfuture_exception_moves_retimes_and_renames_its_occurrence_and_every_later_one()
    {
        CalendarResourceExpansion expansion = Expand(
            [.. Mondays(), .. Future("20261221T090000Z", "DTSTART:20261221T110000Z", "DTEND:20261221T130000Z", "SUMMARY:Moved")],
            "2026-12-01T00:00:00Z",
            "2027-02-01T00:00:00Z");

        Assert.Equal(
            [new(2026, 12, 7, 9, 0, 0), new(2026, 12, 14, 9, 0, 0), new(2026, 12, 21, 11, 0, 0), new(2026, 12, 28, 11, 0, 0), new(2027, 1, 4, 11, 0, 0), new(2027, 1, 11, 11, 0, 0)],
            Starts(expansion));
        Assert.Equal(["Standup", "Standup", "Moved", "Moved", "Moved", "Moved"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
        Assert.All(expansion.Occurrences.Skip(2), occurrence => Assert.Equal(TimeSpan.FromHours(2), occurrence.EndsAt - occurrence.StartsAt));
        Assert.Equal([false, false, true, true, true, true], expansion.Occurrences.Select(occurrence => occurrence.IsException));
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero)), expansion.Occurrences[3].RecurrenceId);
    }

    [Fact]
    public void A_single_exception_after_a_thisandfuture_keeps_its_own_time()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Mondays(),
                .. Future("20261221T090000Z", "DTSTART:20261221T110000Z", "DTEND:20261221T130000Z", "SUMMARY:Moved"),
                .. Event("mondays@example.com", "RECURRENCE-ID:20270104T090000Z", "DTSTART:20270105T090000Z", "DTEND:20270105T100000Z", "SUMMARY:Single"),
            ],
            "2027-01-01T00:00:00Z",
            "2027-02-01T00:00:00Z");

        Assert.Equal([new(2027, 1, 5, 9, 0, 0), new(2027, 1, 11, 11, 0, 0)], Starts(expansion));
        Assert.Equal(["Single", "Moved"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
    }

    [Fact]
    public void Two_thisandfuture_exceptions_apply_in_order_each_from_its_own_occurrence()
    {
        // 第二個以第一個套用之後的發生為基礎（時間與標題相同）、再加上地點；之後又有一個把時間改回原來的
        string[] stacked =
        [
            .. Mondays(),
            .. Future("20261221T090000Z", "DTSTART:20261221T110000Z", "DTEND:20261221T130000Z", "SUMMARY:Moved"),
            .. Future("20270104T090000Z", "DTSTART:20270104T110000Z", "DTEND:20270104T130000Z", "SUMMARY:Moved", "LOCATION:Room 2"),
        ];
        string[] movedBack =
        [
            .. Mondays(),
            .. Future("20261221T090000Z", "DTSTART:20261221T110000Z", "DTEND:20261221T130000Z", "SUMMARY:Moved"),
            .. Future("20270104T090000Z", "DTSTART:20270104T090000Z", "DTEND:20270104T100000Z", "SUMMARY:Standup"),
        ];

        CalendarResourceExpansion first = Expand(stacked, "2026-12-27T00:00:00Z", "2027-02-01T00:00:00Z");
        CalendarResourceExpansion second = Expand(movedBack, "2026-12-27T00:00:00Z", "2027-02-01T00:00:00Z");

        Assert.Equal([new(2026, 12, 28, 11, 0, 0), new(2027, 1, 4, 11, 0, 0), new(2027, 1, 11, 11, 0, 0)], Starts(first));
        Assert.Equal(["", "Room 2", "Room 2"], first.Occurrences.Select(occurrence => occurrence.Location));
        Assert.All(first.Occurrences, occurrence => Assert.Equal("Moved", occurrence.Summary));
        Assert.Equal([new(2026, 12, 28, 11, 0, 0), new(2027, 1, 4, 9, 0, 0), new(2027, 1, 11, 9, 0, 0)], Starts(second));
        Assert.Equal(["Moved", "Standup", "Standup"], second.Occurrences.Select(occurrence => occurrence.Summary));
    }

    [Fact]
    public void A_thisandfuture_moved_by_a_day_keeps_the_wall_clock_of_later_occurrences_across_daylight_saving_time()
    {
        // 美東每週六 9 點；3 月 7 日（標準時間）起改到隔天，3 月 8 日開始日光節約時間：之後仍是星期日 9 點，而不是確切的 23 小時之後
        CalendarResourceExpansion expansion = Expand(
            [
                .. Event("saturdays@example.com", "DTSTART;TZID=America/New_York:20260228T090000", "DTEND;TZID=America/New_York:20260228T100000", "RRULE:FREQ=WEEKLY;COUNT=4"),
                .. Event("saturdays@example.com", "RECURRENCE-ID;RANGE=THISANDFUTURE;TZID=America/New_York:20260307T090000", "DTSTART;TZID=America/New_York:20260308T090000", "DTEND;TZID=America/New_York:20260308T100000"),
            ],
            "2026-02-01T00:00:00Z",
            "2026-04-01T00:00:00Z");

        Assert.Equal([new(2026, 2, 28, 9, 0, 0), new(2026, 3, 8, 9, 0, 0), new(2026, 3, 15, 9, 0, 0), new(2026, 3, 22, 9, 0, 0)], Starts(expansion));
        Assert.Equal(new DateTime(2026, 3, 15, 13, 0, 0), expansion.Occurrences[2].StartsAt.UtcDateTime);
    }

    [Fact]
    public void An_all_day_series_is_expanded_on_dates_and_starts_at_local_midnight()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Event("days@example.com", "DTSTART;VALUE=DATE:20261207", "DTEND;VALUE=DATE:20261209", "RRULE:FREQ=WEEKLY;COUNT=4", "EXDATE;VALUE=DATE:20261214", "SUMMARY:Trip"),
                .. Event("days@example.com", "RECURRENCE-ID;VALUE=DATE:20261221", "DTSTART;VALUE=DATE:20261221", "DTEND;VALUE=DATE:20261222", "SUMMARY:Short trip"),
            ],
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z",
            "Asia/Taipei");

        Assert.Equal([new(2026, 12, 7), new(2026, 12, 21), new(2026, 12, 28)], Starts(expansion));
        Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.IsAllDay));
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 9)), expansion.Occurrences[0].End);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.FromHours(8)), expansion.Occurrences[0].StartsAt);
        Assert.Equal(("Short trip", CalendarTime.OnDate(new DateOnly(2026, 12, 21))), (expansion.Occurrences[1].Summary, expansion.Occurrences[1].RecurrenceId!.Value));
    }

    [Fact]
    public void An_all_day_occurrence_on_the_day_daylight_saving_time_starts_is_still_one_date_long()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("days@example.com", "DTSTART;VALUE=DATE:20260307", "RRULE:FREQ=DAILY;COUNT=3"),
            "2026-03-01T00:00:00Z",
            "2026-03-20T00:00:00Z",
            "America/New_York");

        CalendarOccurrence shortDay = expansion.Occurrences[1];
        Assert.Equal((CalendarTime.OnDate(new DateOnly(2026, 3, 8)), CalendarTime.OnDate(new DateOnly(2026, 3, 9))), (shortDay.Start, shortDay.End));
        Assert.Equal(TimeSpan.FromHours(23), shortDay.EndsAt - shortDay.StartsAt);
    }

    [Fact]
    public void A_floating_series_keeps_its_wall_clock_and_follows_the_local_zone_it_is_read_in()
    {
        string[] floating = Event("floating@example.com", "DTSTART:20261207T090000", "DTEND:20261207T100000", "RRULE:FREQ=DAILY;COUNT=2");

        CalendarResourceExpansion taipei = Expand(floating, "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z", "Asia/Taipei");
        CalendarResourceExpansion newYork = Expand(floating, "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z", "America/New_York");

        Assert.Equal([new(2026, 12, 7, 9, 0, 0), new(2026, 12, 8, 9, 0, 0)], Starts(taipei));
        Assert.Equal(Starts(taipei), Starts(newYork));
        Assert.Equal([new(2026, 12, 7, 1, 0, 0), new(2026, 12, 8, 1, 0, 0)], Instants(taipei));
        Assert.Equal([new(2026, 12, 7, 14, 0, 0), new(2026, 12, 8, 14, 0, 0)], Instants(newYork));
        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 8, 9, 0, 0)), taipei.Occurrences[1].RecurrenceId);
    }

    [Fact]
    public void A_wall_time_skipped_by_daylight_saving_time_moves_forward_and_a_repeated_one_takes_the_earlier_instant()
    {
        CalendarResourceExpansion spring = Expand(
            Event("spring@example.com", "DTSTART;TZID=America/New_York:20260307T023000", "RRULE:FREQ=DAILY;COUNT=3"),
            "2026-03-01T00:00:00Z",
            "2026-03-20T00:00:00Z");
        CalendarResourceExpansion autumn = Expand(
            Event("autumn@example.com", "DTSTART;TZID=America/New_York:20261031T013000", "RRULE:FREQ=DAILY;COUNT=3"),
            "2026-10-25T00:00:00Z",
            "2026-11-10T00:00:00Z");

        Assert.Equal([new(2026, 3, 7, 7, 30, 0), new(2026, 3, 8, 7, 30, 0), new(2026, 3, 9, 6, 30, 0)], Instants(spring));
        Assert.Equal([new(2026, 10, 31, 5, 30, 0), new(2026, 11, 1, 5, 30, 0), new(2026, 11, 2, 6, 30, 0)], Instants(autumn));
    }

    [Fact]
    public void An_hourly_series_steps_through_the_wall_clock_across_the_end_of_daylight_saving_time()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("hourly@example.com", "DTSTART;TZID=America/New_York:20261031T230000", "RRULE:FREQ=HOURLY;COUNT=5"),
            "2026-10-31T00:00:00Z",
            "2026-11-02T00:00:00Z");

        Assert.Equal([new(2026, 10, 31, 23, 0, 0), new(2026, 11, 1, 0, 0, 0), new(2026, 11, 1, 1, 0, 0), new(2026, 11, 1, 2, 0, 0), new(2026, 11, 1, 3, 0, 0)], Starts(expansion));
        Assert.Equal(CalendarExpansion.Complete, Flag(expansion));
    }

    /// <summary>
    /// 程式庫以帶時區的值評估每小時的規則時會停在日光節約時間結束前的那個小時（一直傳回同一個時間；去掉重複的列舉因此永遠不會結束），
    /// 這是改以牆上時間評估的原因。程式庫修正之後這個測試會失敗，提醒重新檢視。
    /// </summary>
    [Fact(Timeout = 10_000)]
    public async Task The_library_alone_repeats_the_hour_before_daylight_saving_time_ends_when_given_a_zoned_start()
    {
        CalendarEvent item = Load(Event("hourly@example.com", "DTSTART;TZID=America/New_York:20261101T000000", "RRULE:FREQ=HOURLY")).Events.Single();

        List<DateTime> starts = await Task.Run(
            () => new RecurrencePatternEvaluator(item.RecurrenceRule!).Evaluate(item.DtStart!, null, null).Take(4).Select(period => period.StartTime.Value).ToList(),
            TestContext.Current.CancellationToken);

        Assert.Equal([new(2026, 11, 1, 0, 0, 0), new(2026, 11, 1, 1, 0, 0), new(2026, 11, 1, 1, 0, 0), new(2026, 11, 1, 1, 0, 0)], starts);
    }

    [Fact]
    public void A_series_in_a_zone_the_file_defines_follows_its_rules_with_its_exdate_and_exception()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. CustomizedSouthern,
                .. Event(
                    "southern@example.com",
                    "DTSTART;TZID=Customized Time Zone:20260329T090000",
                    "DTEND;TZID=Customized Time Zone:20260329T100000",
                    "RRULE:FREQ=WEEKLY;COUNT=4",
                    "EXDATE;TZID=Customized Time Zone:20260412T090000"),
                .. Event("southern@example.com", "RECURRENCE-ID;TZID=Customized Time Zone:20260419T090000", "DTSTART;TZID=Customized Time Zone:20260419T140000", "DTEND;TZID=Customized Time Zone:20260419T150000"),
            ],
            "2026-03-01T00:00:00Z",
            "2026-05-01T00:00:00Z");

        Assert.Equal([new(2026, 3, 28, 22, 0, 0), new(2026, 4, 4, 23, 0, 0), new(2026, 4, 19, 4, 0, 0)], Instants(expansion));
        Assert.Equal([TimeSpan.FromHours(11), TimeSpan.FromHours(10), TimeSpan.FromHours(10)], expansion.Occurrences.Select(occurrence => occurrence.Start.Instant!.Value.Offset));
    }

    [Fact]
    public void A_windows_zone_name_and_an_outlook_display_name_are_expanded_in_the_zone_they_mean()
    {
        CalendarResourceExpansion windows = Expand(
            Event("windows@example.com", "DTSTART;TZID=Taipei Standard Time:20261207T090000", "RRULE:FREQ=WEEKLY;COUNT=2"),
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");
        CalendarResourceExpansion outlook = Expand(
            [.. OutlookEastern, .. Event("outlook@example.com", "DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":20260301T090000", "RRULE:FREQ=WEEKLY;COUNT=3")],
            "2026-02-01T00:00:00Z",
            "2026-04-01T00:00:00Z");

        Assert.Equal([new(2026, 12, 7, 1, 0, 0), new(2026, 12, 14, 1, 0, 0)], Instants(windows));
        Assert.Equal([new(2026, 3, 1, 14, 0, 0), new(2026, 3, 8, 13, 0, 0), new(2026, 3, 15, 13, 0, 0)], Instants(outlook));
    }

    [Fact]
    public void The_start_is_the_first_occurrence_even_when_the_rule_does_not_produce_it_and_count_includes_it()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("tuesday@example.com", "DTSTART:20261208T090000Z", "RRULE:FREQ=WEEKLY;BYDAY=MO;COUNT=3"),
            "2026-12-01T00:00:00Z",
            "2027-02-01T00:00:00Z");

        Assert.Equal([new(2026, 12, 8, 9, 0, 0), new(2026, 12, 14, 9, 0, 0), new(2026, 12, 21, 9, 0, 0)], Starts(expansion));
    }

    [Fact]
    public void An_until_written_as_a_date_includes_that_whole_day_of_a_timed_series()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("until@example.com", "DTSTART;TZID=Asia/Taipei:20261207T210000", "RRULE:FREQ=DAILY;UNTIL=20261209"),
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal(On(2026, 12, 21, 7, 8, 9), Starts(expansion));
    }

    [Fact]
    public void A_single_event_is_one_occurrence_without_an_identity_and_one_without_length_counts_at_the_window_start()
    {
        string[] single = Event("single@example.com", "DTSTART:20261207T090000Z", "SUMMARY:Reminder");

        CalendarResourceExpansion atStart = Expand(single, "2026-12-07T09:00:00Z", "2026-12-07T10:00:00Z");
        CalendarResourceExpansion atEnd = Expand(single, "2026-12-07T08:00:00Z", "2026-12-07T09:00:00Z");

        CalendarOccurrence occurrence = Assert.Single(atStart.Occurrences);
        Assert.Null(occurrence.RecurrenceId);
        Assert.False(occurrence.IsRecurring);
        Assert.False(occurrence.IsException);
        Assert.Equal(occurrence.StartsAt, occurrence.EndsAt);
        Assert.Empty(atEnd.Occurrences);
    }

    [Fact]
    public void Each_uid_of_a_resource_is_its_own_series_and_occurrences_are_sorted_together()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Event("b@example.com", "DTSTART:20261208T090000Z", "RRULE:FREQ=DAILY;COUNT=2", "SUMMARY:B"),
                .. Event("a@example.com", "DTSTART:20261207T120000Z", "RRULE:FREQ=DAILY;COUNT=3", "SUMMARY:A"),
            ],
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal(["a@example.com", "b@example.com"], expansion.Series.Keys.Order());
        Assert.Equal(["A", "B", "A", "B", "A"], expansion.Occurrences.Select(occurrence => occurrence.Summary));
    }

    [Fact]
    public void A_resource_with_only_exceptions_shows_each_at_its_own_time()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Event("invited@example.com", "RECURRENCE-ID:20261214T090000Z", "DTSTART:20261214T100000Z", "DTEND:20261214T110000Z", "SUMMARY:Only this one"),
                .. Event("invited@example.com", "RECURRENCE-ID:20261228T090000Z", "DTSTART:20261228T090000Z", "DTEND:20261228T100000Z", "SUMMARY:And this one"),
            ],
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z");

        Assert.Equal([new(2026, 12, 14, 10, 0, 0), new(2026, 12, 28, 9, 0, 0)], Starts(expansion));
        Assert.All(expansion.Occurrences, occurrence => Assert.True(occurrence.IsException && occurrence.IsRecurring));
        Assert.Equal(CalendarTime.At(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero)), expansion.Occurrences[0].RecurrenceId);
    }

    [Fact]
    public void My_answer_on_an_exception_applies_to_that_occurrence_only()
    {
        CalendarResourceExpansion expansion = Expand(
            [
                .. Mondays("ATTENDEE;PARTSTAT=ACCEPTED:mailto:me@example.com"),
                .. Event("mondays@example.com", "RECURRENCE-ID:20261214T090000Z", "DTSTART:20261214T090000Z", "DTEND:20261214T100000Z", "ATTENDEE;PARTSTAT=DECLINED:mailto:me@example.com"),
            ],
            "2026-12-01T00:00:00Z",
            "2026-12-22T00:00:00Z");

        Assert.Equal([InviteParticipation.Accepted, InviteParticipation.Declined, InviteParticipation.Accepted], expansion.Occurrences.Select(occurrence => occurrence.MyParticipation));
    }

    [Fact]
    public void The_resource_identity_its_calendar_and_its_unsynced_change_are_carried_by_every_occurrence()
    {
        CalendarResourceExpansion expansion = CalendarResourceExpander.Expand(
            Resource(Text(Mondays()), id: 7, calendar: 3, unsynced: true),
            Window("2026-12-01T00:00:00Z", "2026-12-15T00:00:00Z"),
            Utc,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, expansion.Occurrences.Count);
        Assert.All(expansion.Occurrences, occurrence => Assert.Equal((7L, 3L, true, "mondays@example.com"), (occurrence.Resource.Value, occurrence.Calendar.Value, occurrence.HasUnsyncedChange, occurrence.Uid)));
    }

    [Fact]
    public void An_unreadable_or_too_large_resource_or_an_empty_window_has_no_occurrences()
    {
        string tooLarge = Text([.. Mondays($"DESCRIPTION:{new string('x', CalendarResourceParser.MaxLength)}")]);
        CalendarWindow window = Window("2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z");

        Assert.Same(CalendarResourceExpansion.Empty, CalendarResourceExpander.Expand(Resource("not a calendar"), window, Utc, TestContext.Current.CancellationToken));
        Assert.Same(CalendarResourceExpansion.Empty, CalendarResourceExpander.Expand(Resource(tooLarge), window, Utc, TestContext.Current.CancellationToken));
        Assert.Same(CalendarResourceExpansion.Empty, CalendarResourceExpander.Expand(Resource(Text(Mondays())), Window("2027-01-01T00:00:00Z", "2026-12-01T00:00:00Z"), Utc, TestContext.Current.CancellationToken));
        Assert.Same(CalendarResourceExpansion.Empty, CalendarResourceExpander.Expand(Resource(Text(Mondays("RRULE:FREQ=WEEKLY;BYSETPOS=0"))), window, Utc, TestContext.Current.CancellationToken));
    }

    /// <summary>日光節約時間開始時跳過的 2 點移到 3 點，與 3 點是同一次：同一個時刻只出現一次，寫成 2 點或 3 點的 <c>EXDATE</c> 都去掉它。</summary>
    [Fact]
    public void A_slot_skipped_by_daylight_saving_time_merges_with_the_slot_it_moves_to()
    {
        string[] hourly = Event("hourly@example.com", "DTSTART;TZID=America/New_York:20260308T000000", "RRULE:FREQ=HOURLY;COUNT=5");

        CalendarResourceExpansion expansion = Expand(hourly, "2026-03-08T00:00:00Z", "2026-03-09T00:00:00Z");
        CalendarResourceExpansion skippedTwo = Expand([.. hourly[..^1], "EXDATE;TZID=America/New_York:20260308T020000", "END:VEVENT"], "2026-03-08T00:00:00Z", "2026-03-09T00:00:00Z");
        CalendarResourceExpansion skippedThree = Expand([.. hourly[..^1], "EXDATE;TZID=America/New_York:20260308T030000", "END:VEVENT"], "2026-03-08T00:00:00Z", "2026-03-09T00:00:00Z");

        Assert.Equal([new(2026, 3, 8, 5, 0, 0), new(2026, 3, 8, 6, 0, 0), new(2026, 3, 8, 7, 0, 0), new(2026, 3, 8, 8, 0, 0)], Instants(expansion));
        Assert.Equal(expansion.Occurrences.Count, expansion.Occurrences.Select(occurrence => (occurrence.Uid, occurrence.RecurrenceId)).Distinct().Count());
        Assert.Equal([new(2026, 3, 8, 5, 0, 0), new(2026, 3, 8, 6, 0, 0), new(2026, 3, 8, 8, 0, 0)], Instants(skippedTwo));
        Assert.Equal(Instants(skippedTwo), Instants(skippedThree));
    }

    /// <summary>期限寫在 9999 年最後一秒（換到東八區已經是一萬年）：照常展開，不會溢位。</summary>
    [Fact]
    public void An_until_at_the_end_of_the_last_representable_year_expands_without_overflowing()
    {
        CalendarResourceExpansion expansion = Expand(
            Event("forever@example.com", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY;UNTIL=99991231T235959Z", "EXDATE:99991231T235959Z"),
            "2026-12-01T00:00:00Z",
            "2027-01-01T00:00:00Z",
            "Asia/Taipei");

        Assert.Equal(On(2026, 12, 9, 7, 14, 21, 28), Starts(expansion));
        Assert.Equal(CalendarExpansion.Complete, Flag(expansion));
    }
}
