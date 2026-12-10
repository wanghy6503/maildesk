using System.Globalization;
using Ical.Net.CalendarComponents;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using Microsoft.Extensions.DependencyInjection;
using NodaTime.TimeZones;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Calendar.TimeZones;

/// <summary>
/// 事件編輯用的時區：正式名稱的清單（不含別名）與排序、在地化的名稱、位移、查詢別名與 UTC、本機時區的對應，
/// 以及牆上時間與確切時刻的換算在日光節約時間開始與結束時與行事曆的時區層一致。
/// </summary>
public sealed class CalendarTimeZoneCatalogTests
{
    private static readonly DateTimeOffset Winter = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Summer = new(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly CalendarTimeZoneCatalog _catalog = new(new LocalTime(TimeZoneInfo.Utc));

    [Fact]
    public void The_list_has_every_canonical_name_of_the_database_and_no_alias()
    {
        IReadOnlyList<CalendarTimeZoneInfo> zones = _catalog.GetZones(Winter);
        IDictionary<string, string> canonical = TzdbDateTimeZoneSource.Default.CanonicalIdMap;

        Assert.Equal(canonical.Count(pair => pair.Key == pair.Value), zones.Count);
        Assert.All(zones, zone => Assert.Equal(zone.Id, canonical[zone.Id]));
        Assert.Contains(zones, zone => zone.Id == "Asia/Taipei");
        Assert.Contains(zones, zone => zone.Id == "Europe/London");
        Assert.DoesNotContain(zones, zone => zone.Id is "Asia/Calcutta" or "US/Eastern" or "GB" or "UTC");
        Assert.Equal(zones.Count, zones.Select(zone => zone.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_list_is_ordered_by_the_offset_at_the_instant_and_then_by_name()
    {
        IReadOnlyList<CalendarTimeZoneInfo> zones = _catalog.GetZones(Summer);

        for (int index = 1; index < zones.Count; index++)
        {
            CalendarTimeZoneInfo before = zones[index - 1];
            CalendarTimeZoneInfo after = zones[index];
            Assert.True(
                before.Offset < after.Offset || (before.Offset == after.Offset && string.CompareOrdinal(before.Id, after.Id) < 0),
                $"{before.Id} ({before.Offset}) is listed before {after.Id} ({after.Offset})");
        }
    }

    [Fact]
    public void The_offset_is_the_offset_of_the_zone_at_the_instant_asked_for()
    {
        Assert.Equal(TimeSpan.FromHours(8), _catalog.Find("Asia/Taipei", Winter)!.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), _catalog.Find("America/New_York", Winter)!.Offset);
        Assert.Equal(TimeSpan.FromHours(-4), _catalog.Find("America/New_York", Summer)!.Offset);
        Assert.Equal(new TimeSpan(5, 30, 0), _catalog.GetZones(Summer).Single(zone => zone.Id == "Asia/Kolkata").Offset);
    }

    [Fact]
    public void A_zone_with_a_windows_counterpart_is_named_by_windows_and_others_by_their_database_name()
    {
        string taipei = TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time").DisplayName;
        string berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time").DisplayName;
        IReadOnlyList<CalendarTimeZoneInfo> zones = _catalog.GetZones(Winter);

        Assert.Equal(taipei, zones.Single(zone => zone.Id == "Asia/Taipei").DisplayName);
        Assert.Equal(berlin, zones.Single(zone => zone.Id == "Europe/Berlin").DisplayName);
        Assert.Equal(berlin, zones.Single(zone => zone.Id == "Europe/Rome").DisplayName);
        Assert.NotEqual("Asia/Taipei", taipei);

        // 資料庫中沒有 Windows 對照的正式名稱以名稱本身顯示
        HashSet<string> mapped = [.. TzdbDateTimeZoneSource.Default.WindowsMapping.MapZones
            .SelectMany(map => map.TzdbIds)
            .Select(id => TzdbDateTimeZoneSource.Default.CanonicalIdMap.TryGetValue(id, out string? canonical) ? canonical : id)];
        CalendarTimeZoneInfo unmapped = zones.First(zone => !mapped.Contains(zone.Id));
        Assert.Equal(unmapped.Id, unmapped.DisplayName);
    }

    [Fact]
    public void Aliases_and_utc_are_found_but_names_outside_the_database_are_not()
    {
        CalendarTimeZoneInfo? alias = _catalog.Find("Asia/Calcutta", Winter);
        CalendarTimeZoneInfo? utc = _catalog.Find("UTC", Winter);

        Assert.Equal("Asia/Calcutta", alias?.Id);
        Assert.Equal(_catalog.Find("Asia/Kolkata", Winter)!.DisplayName, alias!.DisplayName);
        Assert.Equal(TimeSpan.Zero, utc?.Offset);
        Assert.Null(_catalog.Find("(UTC+08:00) Taipei", Winter));
        Assert.Null(_catalog.Find("Taipei Standard Time", Winter));
        Assert.Null(_catalog.Find(string.Empty, Winter));
        Assert.Throws<ArgumentException>(() => _catalog.ToInstant(new DateTime(2026, 1, 1, 9, 0, 0), "Customized Time Zone"));
        Assert.Throws<ArgumentException>(() => _catalog.ToWall(Winter, "Customized Time Zone"));
    }

    [Theory]
    [InlineData("Taipei Standard Time", "Asia/Taipei")]
    [InlineData("Pacific Standard Time", "America/Los_Angeles")]
    [InlineData("W. Europe Standard Time", "Europe/Berlin")]
    [InlineData("India Standard Time", "Asia/Kolkata")]
    public void The_local_zone_is_the_database_name_of_the_windows_zone(string windowsId, string expected) =>
        Assert.Equal(expected, new CalendarTimeZoneCatalog(new LocalTime(TimeZoneInfo.FindSystemTimeZoneById(windowsId))).LocalZoneId);

    [Fact]
    public void A_local_zone_without_a_database_name_is_utc()
    {
        TimeZoneInfo custom = TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");

        Assert.Equal("UTC", new CalendarTimeZoneCatalog(new LocalTime(custom)).LocalZoneId);
        Assert.NotNull(_catalog.Find("UTC", Winter));
    }

    [Theory]
    [InlineData("America/New_York", "20260308T013000")]
    [InlineData("America/New_York", "20260308T023000")]
    [InlineData("America/New_York", "20260308T030000")]
    [InlineData("America/New_York", "20261101T013000")]
    [InlineData("America/New_York", "20261101T020000")]
    [InlineData("Europe/Berlin", "20260329T021500")]
    [InlineData("Europe/Berlin", "20261025T023000")]
    [InlineData("Australia/Lord_Howe", "20261004T021500")]
    [InlineData("Australia/Lord_Howe", "20260405T014500")]
    [InlineData("Asia/Taipei", "20261210T090000")]
    public void Wall_times_become_the_same_instants_as_in_the_calendar_time_zone_layer(string zone, string wall)
    {
        IcalCalendar calendar = Load(Event("sample@example.org", $"DTSTART;TZID={zone}:{wall}"));
        CalendarEvent item = calendar.Events.Single();
        CalendarTime expected = new CalendarTimeZoneResolver(calendar).TimeOf(item.DtStart!);

        DateTimeOffset instant = _catalog.ToInstant(DateTime.ParseExact(wall, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), zone);

        Assert.Equal(expected.Instant, instant);
        Assert.Equal(expected.Instant!.Value.Offset, instant.Offset);
    }

    [Fact]
    public void A_skipped_wall_time_moves_forward_and_a_repeated_one_takes_the_earlier_instant()
    {
        DateTimeOffset skipped = _catalog.ToInstant(new DateTime(2026, 3, 8, 2, 30, 0), "America/New_York");
        DateTimeOffset repeated = _catalog.ToInstant(new DateTime(2026, 11, 1, 1, 30, 0), "America/New_York");

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-4)), skipped);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-4)), repeated);
    }

    [Theory]
    [InlineData("America/New_York", "2026-03-08T06:59:00Z", "2026-03-08T01:59:00")]
    [InlineData("America/New_York", "2026-03-08T07:00:00Z", "2026-03-08T03:00:00")]
    [InlineData("America/New_York", "2026-11-01T05:30:00Z", "2026-11-01T01:30:00")]
    [InlineData("America/New_York", "2026-11-01T06:30:00Z", "2026-11-01T01:30:00")]
    [InlineData("Europe/Berlin", "2026-10-25T00:30:00Z", "2026-10-25T02:30:00")]
    [InlineData("Europe/Berlin", "2026-10-25T01:30:00Z", "2026-10-25T02:30:00")]
    [InlineData("Asia/Taipei", "2026-12-10T01:00:00Z", "2026-12-10T09:00:00")]
    public void Instants_show_the_wall_time_of_the_zone_around_daylight_saving_changes(string zone, string instant, string wall)
    {
        DateTime result = _catalog.ToWall(DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture), zone);

        Assert.Equal(DateTime.Parse(wall, CultureInfo.InvariantCulture), result);
        Assert.Equal(DateTimeKind.Unspecified, result.Kind);
    }

    [Fact]
    public void The_registration_provides_the_catalog_with_the_local_zone_of_the_time_provider()
    {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new LocalTime(TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time")));
        services.AddCalendarTimeZones();
        using ServiceProvider provider = services.BuildServiceProvider();

        ICalendarTimeZones zones = provider.GetRequiredService<ICalendarTimeZones>();

        Assert.IsType<CalendarTimeZoneCatalog>(zones);
        Assert.Equal("Asia/Taipei", zones.LocalZoneId);
    }

    private sealed class LocalTime(TimeZoneInfo zone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => zone;
    }
}
