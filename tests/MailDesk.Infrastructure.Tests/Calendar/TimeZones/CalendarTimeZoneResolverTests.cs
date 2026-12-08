using Ical.Net.CalendarComponents;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Calendar.TimeZones;

/// <summary>
/// TZID 的解析與時間的換算：資料庫的名稱、Windows 名稱、檔內定義（Outlook 的顯示名稱、自訂時區）、過期的定義、浮動、
/// 不存在與重複的牆上時間、UTC 的各種寫法、帶前綴的名稱，以及全天與長度的計算。
/// </summary>
public sealed class CalendarTimeZoneResolverTests
{
    [Fact]
    public void A_windows_name_is_mapped_to_its_iana_zone()
    {
        (CalendarTime start, string? zone) = Start([], "DTSTART;TZID=Taipei Standard Time:20261210T090000");

        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8)), start.Instant);
        Assert.Equal("Asia/Taipei", zone);
    }

    [Theory]
    [InlineData("Pacific Standard Time", "20260701T120000", "America/Los_Angeles", 19)]
    [InlineData("W. Europe Standard Time", "20240115T160000", "Europe/Berlin", 15)]
    public void A_windows_name_without_a_definition_in_the_file_reads_at_the_instant_it_means(string tzid, string wall, string iana, int utcHour)
    {
        (CalendarTime start, string? zone) = Start([], $"DTSTART;TZID={tzid}:{wall}");

        Assert.Equal(utcHour, start.Instant!.Value.UtcDateTime.Hour);
        Assert.Equal(iana, zone);
    }

    [Fact]
    public void An_outlook_display_name_reads_through_the_definition_in_the_file_as_a_fixed_offset()
    {
        (CalendarTime start, string? zone) = Start(OutlookTaipei, "DTSTART;TZID=\"(UTC+08:00) Taipei\":20260710T090000");

        Assert.Equal(new DateTimeOffset(2026, 7, 10, 9, 0, 0, TimeSpan.FromHours(8)), start.Instant);
        Assert.Equal("UTC+08", zone);
    }

    [Theory]
    [InlineData("20260710T090000", -4)]
    [InlineData("20260115T090000", -5)]
    [InlineData("20260308T030000", -4)]
    [InlineData("20260308T015959", -5)]
    [InlineData("20261101T030000", -5)]
    public void An_outlook_display_name_with_daylight_rules_follows_the_observance_in_effect(string wall, int hours)
    {
        (CalendarTime start, string? zone) = Start(OutlookEastern, $"DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":{wall}");

        Assert.Equal(TimeSpan.FromHours(hours), start.Instant!.Value.Offset);
        Assert.StartsWith(DefinedTimeZonePrefix, zone, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("20260115T120000", 11)]
    [InlineData("20260710T120000", 10)]
    [InlineData("20260405T023000", 11)]
    [InlineData("20260405T030000", 10)]
    [InlineData("20261004T030000", 11)]
    public void A_customized_zone_with_southern_daylight_rules_reads_through_its_definition(string wall, int hours)
    {
        (CalendarTime start, _) = Start(CustomizedSouthern, $"DTSTART;TZID=Customized Time Zone:{wall}");

        Assert.Equal(TimeSpan.FromHours(hours), start.Instant!.Value.Offset);
    }

    [Fact]
    public void A_known_name_reads_through_the_database_and_not_through_a_stale_definition_in_the_file()
    {
        // 墨西哥市 2023 年 7 月是 -06:00（已廢除日光節約時間），過期的定義會算成 -05:00
        (CalendarTime start, string? zone) = Start(StaleMexicoCity, "DTSTART;TZID=America/Mexico_City:20230701T120000");

        Assert.Equal(new DateTimeOffset(2023, 7, 1, 18, 0, 0, TimeSpan.Zero), start.Instant!.Value.ToUniversalTime());
        Assert.Equal("America/Mexico_City", zone);
    }

    [Fact]
    public void One_files_definition_never_moves_another_files_times()
    {
        (CalendarTime withDefinition, _) = Start(StaleMexicoCity, "DTSTART;TZID=America/Mexico_City:20260701T120000");
        (CalendarTime withoutDefinition, _) = Start([], "DTSTART;TZID=America/Mexico_City:20260701T120000");

        Assert.Equal(new DateTimeOffset(2026, 7, 1, 18, 0, 0, TimeSpan.Zero), withDefinition.Instant!.Value.ToUniversalTime());
        Assert.Equal(withDefinition, withoutDefinition);
    }

    [Theory]
    [InlineData("DTSTART:20261210T090000")]
    [InlineData("DTSTART;TZID=Not A Real Zone:20261210T090000")]
    public void A_time_without_a_zone_or_with_an_unknown_zone_without_a_definition_is_floating(string line)
    {
        (CalendarTime start, string? zone) = Start([], line);

        Assert.Equal(CalendarTimeKind.Floating, start.Kind);
        Assert.Equal(new DateTime(2026, 12, 10, 9, 0, 0), start.Floating);
        Assert.Null(zone);
    }

    [Theory]
    [InlineData("America/New_York", "20260308T023000", "2026-03-08T07:30:00Z", -4)]
    [InlineData("America/New_York", "20261101T013000", "2026-11-01T05:30:00Z", -4)]
    [InlineData("America/New_York", "20261101T020000", "2026-11-01T07:00:00Z", -5)]
    [InlineData("(UTC-05:00) Eastern Time (US & Canada)", "20260308T023000", "2026-03-08T07:30:00Z", -4)]
    [InlineData("(UTC-05:00) Eastern Time (US & Canada)", "20261101T013000", "2026-11-01T05:30:00Z", -4)]
    public void A_skipped_wall_time_moves_forward_and_a_repeated_one_takes_the_earlier_instant(string tzid, string wall, string utc, int hours)
    {
        (CalendarTime start, _) = Start(OutlookEastern, $"DTSTART;TZID=\"{tzid}\":{wall}");

        Assert.Equal(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), start.Instant);
        Assert.Equal(TimeSpan.FromHours(hours), start.Instant!.Value.Offset);
    }

    [Theory]
    [InlineData("DTSTART;TZID=UTC:20260701T120000")]
    [InlineData("DTSTART;TZID=Etc/UTC:20260701T120000")]
    [InlineData("DTSTART;TZID=GMT:20260701T120000")]
    [InlineData("DTSTART:20260701T120000Z")]
    [InlineData("DTSTART;TZID=America/New_York:20260701T120000Z")]
    public void Every_way_of_writing_utc_is_utc_and_a_trailing_z_ignores_the_tzid(string line)
    {
        (CalendarTime start, string? zone) = Start([], line);

        Assert.Equal(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), start.Instant);
        Assert.Equal("UTC", zone);
    }

    [Theory]
    [InlineData("UTC")]
    [InlineData("GMT")]
    [InlineData("Z")]
    public void A_definition_in_the_file_cannot_redefine_utc(string tzid)
    {
        string[] hostile = ["BEGIN:VTIMEZONE", $"TZID:{tzid}", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0500", "TZOFFSETTO:+0500", "END:STANDARD", "END:VTIMEZONE"];

        (CalendarTime start, _) = Start(hostile, $"DTSTART;TZID={tzid}:20240115T150000");

        Assert.Equal(new DateTimeOffset(2024, 1, 15, 15, 0, 0, TimeSpan.Zero), start.Instant);
    }

    [Theory]
    [InlineData("/Europe/Vienna")]
    [InlineData("/example.org/2026a/Europe/Vienna")]
    public void A_tzid_with_a_slash_prefix_is_matched_without_it(string tzid)
    {
        (CalendarTime start, string? zone) = Start([], $"DTSTART;TZID={tzid}:20260917T170000");

        Assert.Equal(new DateTimeOffset(2026, 9, 17, 17, 0, 0, TimeSpan.FromHours(2)), start.Instant);
        Assert.Equal("Europe/Vienna", zone);
    }

    [Fact]
    public void A_definition_with_a_slash_prefix_matches_the_same_name_without_it()
    {
        string[] zone = ["BEGIN:VTIMEZONE", "TZID:/Custom Zone", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0530", "TZOFFSETTO:+0530", "END:STANDARD", "END:VTIMEZONE"];

        (CalendarTime start, _) = Start(zone, "DTSTART;TZID=Custom Zone:20260701T120000");

        Assert.Equal(new DateTimeOffset(2026, 7, 1, 6, 30, 0, TimeSpan.Zero), start.Instant!.Value.ToUniversalTime());
    }

    [Fact]
    public void A_rule_on_the_first_sunday_on_or_after_a_date_starts_daylight_time_on_that_sunday()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:Customized Time Zone",
            "BEGIN:STANDARD", "DTSTART:19701101T020000", "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=SU;BYMONTHDAY=1,2,3,4,5,6,7", "TZOFFSETFROM:-0400", "TZOFFSETTO:-0500", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:19700308T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=SU;BYMONTHDAY=8,9,10,11,12,13,14", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0400", "END:DAYLIGHT",
            "END:VTIMEZONE",
        ];

        (CalendarTime saturday, _) = Start(zone, "DTSTART;TZID=Customized Time Zone:20260307T120000");
        (CalendarTime sunday, _) = Start(zone, "DTSTART;TZID=Customized Time Zone:20260308T120000");

        Assert.Equal(TimeSpan.FromHours(-5), saturday.Instant!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(-4), sunday.Instant!.Value.Offset);
    }

    [Fact]
    public void A_daylight_rule_that_ended_no_longer_applies_after_its_until()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:Customized Time Zone",
            "BEGIN:STANDARD", "DTSTART:19701025T020000", "RRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0600", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:19700405T020000", "RRULE:FREQ=YEARLY;BYMONTH=4;BYDAY=1SU;UNTIL=20220403T080000Z", "TZOFFSETFROM:-0600", "TZOFFSETTO:-0500", "END:DAYLIGHT",
            "END:VTIMEZONE",
        ];

        (CalendarTime before, _) = Start(zone, "DTSTART;TZID=Customized Time Zone:20220701T120000");
        (CalendarTime after, _) = Start(zone, "DTSTART;TZID=Customized Time Zone:20230701T120000");

        Assert.Equal(TimeSpan.FromHours(-5), before.Instant!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(-6), after.Instant!.Value.Offset);
    }

    [Fact]
    public void Transitions_listed_as_dates_apply_from_each_date()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:Customized Time Zone",
            "BEGIN:STANDARD", "DTSTART:20250101T000000", "RDATE:20251001T000000,20261001T000000", "TZOFFSETFROM:+0300", "TZOFFSETTO:+0200", "END:STANDARD",
            "BEGIN:DAYLIGHT", "DTSTART:20250601T000000", "RDATE:20260601T000000", "TZOFFSETFROM:+0200", "TZOFFSETTO:+0300", "END:DAYLIGHT",
            "END:VTIMEZONE",
        ];

        Assert.Equal(TimeSpan.FromHours(2), Start(zone, "DTSTART;TZID=Customized Time Zone:20260301T120000").Start.Instant!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(3), Start(zone, "DTSTART;TZID=Customized Time Zone:20260701T120000").Start.Instant!.Value.Offset);
        Assert.Equal(TimeSpan.FromHours(2), Start(zone, "DTSTART;TZID=Customized Time Zone:20261101T120000").Start.Instant!.Value.Offset);
    }

    [Fact]
    public void Identical_definitions_get_the_same_identifier_and_different_ones_do_not()
    {
        string[] other = [.. CustomizedSouthern.Select(line => line.Replace("BYDAY=1SU;BYMONTH=10", "BYDAY=2SU;BYMONTH=10", StringComparison.Ordinal))];

        string? first = Start(CustomizedSouthern, "DTSTART;TZID=Customized Time Zone:20260701T120000").Zone;
        string? again = Start(CustomizedSouthern, "DTSTART;TZID=Customized Time Zone:20260101T120000").Zone;
        string? different = Start(other, "DTSTART;TZID=Customized Time Zone:20260701T120000").Zone;

        Assert.Equal(first, again);
        Assert.NotEqual(first, different);
    }

    /// <summary>每秒重複的觀測規則若被展開，從 1970 年到事件的時間要數十億次；只有每年的規則會被計算。</summary>
    [Fact(Timeout = 30_000)]
    public async Task A_definition_with_a_frequent_rule_or_many_observances_resolves_at_once()
    {
        string[] frequent = ["BEGIN:VTIMEZONE", "TZID:Hostile", "BEGIN:STANDARD", "DTSTART:19700101T000000", "RRULE:FREQ=SECONDLY", "TZOFFSETFROM:+0100", "TZOFFSETTO:+0100", "END:STANDARD", "END:VTIMEZONE"];
        List<string> many = ["BEGIN:VTIMEZONE", "TZID:Many"];
        for (int year = 1601; year < 3601; year++)
        {
            string kind = year % 2 == 0 ? "STANDARD" : "DAYLIGHT";
            many.AddRange([$"BEGIN:{kind}", $"DTSTART:{year}0301T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU", $"TZOFFSETFROM:+0{year % 2}00", $"TZOFFSETTO:+0{(year + 1) % 2}00", $"END:{kind}"]);
        }

        many.Add("END:VTIMEZONE");

        (CalendarTime one, CalendarTime two) = await Task.Run(
            () => (Start(frequent, "DTSTART;TZID=Hostile:20261210T090000").Start, Start([.. many], "DTSTART;TZID=Many:20261210T090000").Start),
            TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromHours(1), one.Instant!.Value.Offset);
        Assert.Equal(CalendarTimeKind.Instant, two.Kind);
    }

    [Fact]
    public void An_all_day_value_is_a_date_with_an_exclusive_end_and_one_day_without_an_end()
    {
        CalendarTimeResolution single = Resolve([], "DTSTART;VALUE=DATE:20261224");
        CalendarTimeResolution spanning = Resolve([], "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261227");
        CalendarTimeResolution lasting = Resolve([], "DTSTART;VALUE=DATE:20261224", "DURATION:P2D");

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 24)), single.Start);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 25)), single.End);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 27)), spanning.End);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 26)), lasting.End);
    }

    [Fact]
    public void An_all_day_event_on_a_daylight_saving_day_is_still_one_whole_day()
    {
        CalendarTimeResolution day = Resolve([], "DTSTART;TZID=America/New_York;VALUE=DATE:20260308", "DURATION:P1D");

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 3, 8)), day.Start);
        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 3, 9)), day.End);
    }

    [Fact]
    public void An_all_day_end_that_is_not_after_the_start_becomes_the_next_day()
    {
        CalendarTimeResolution same = Resolve([], "DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261224");

        Assert.Equal(CalendarTime.OnDate(new DateOnly(2026, 12, 25)), same.End);
    }

    [Fact]
    public void A_day_long_duration_keeps_the_wall_time_across_a_daylight_saving_change_and_hours_are_exact()
    {
        CalendarTimeResolution day = Resolve([], "DTSTART;TZID=America/New_York:20260307T120000", "DURATION:P1D");
        CalendarTimeResolution hours = Resolve([], "DTSTART;TZID=America/New_York:20260307T120000", "DURATION:PT24H");

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.FromHours(-4)), day.End.Instant);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 13, 0, 0, TimeSpan.FromHours(-4)), hours.End.Instant);
    }

    [Fact]
    public void A_duration_in_a_customized_zone_is_computed_through_its_definition()
    {
        CalendarTimeResolution meeting = Resolve(CustomizedSouthern, "DTSTART;TZID=Customized Time Zone:20260710T090000", "DURATION:PT1H30M");

        Assert.Equal(new DateTimeOffset(2026, 7, 10, 10, 30, 0, TimeSpan.FromHours(10)), meeting.End.Instant);
    }

    [Theory]
    [InlineData("DTEND;TZID=Asia/Taipei:20261210T080000")]
    [InlineData("DURATION:-PT1H")]
    [InlineData("DTEND;VALUE=DATE:20261211")]
    public void A_timed_end_before_the_start_or_of_another_kind_ends_at_the_start(string end)
    {
        CalendarTimeResolution meeting = Resolve([], "DTSTART;TZID=Asia/Taipei:20261210T090000", end);

        Assert.Equal(meeting.Start, meeting.End);
    }

    [Fact]
    public void A_floating_start_has_a_floating_end()
    {
        CalendarTimeResolution meeting = Resolve([], "DTSTART:20261210T090000", "DURATION:P1DT2H");

        Assert.Equal(CalendarTime.FloatingAt(new DateTime(2026, 12, 11, 11, 0, 0)), meeting.End);
    }

    private const string DefinedTimeZonePrefix = "X-MailDesk-";

    private static (CalendarTime Start, string? Zone) Start(string[] zones, string start)
    {
        IcalCalendar calendar = Load([.. zones, .. Event("sample@example.org", start)]);
        CalendarEvent item = calendar.Events.Single();
        var resolver = new CalendarTimeZoneResolver(calendar);
        string? zone = item.DtStart!.IsUtc ? "UTC" : resolver.Resolve(item.DtStart.TzId)?.Id;
        return (resolver.TimeOf(item.DtStart), zone);
    }

    private static CalendarTimeResolution Resolve(string[] zones, params string[] lines)
    {
        IcalCalendar calendar = Load([.. zones, .. Event("sample@example.org", lines)]);
        CalendarEvent item = calendar.Events.Single();
        var resolver = new CalendarTimeZoneResolver(calendar);
        return new CalendarTimeResolution(resolver.TimeOf(item.DtStart!), resolver.EndOf(item.DtStart!, item.DtEnd, item.Duration));
    }

    private sealed record CalendarTimeResolution(CalendarTime Start, CalendarTime End);
}
