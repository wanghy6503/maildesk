using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using NodaTime;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 展開的快取：同一個視窗不重複展開、版本或原文（以及我的位址、時區）改變時重新展開、補齊只展開缺少的部分、跨過兩段的發生不重複、
/// 不相連的視窗重新展開、失效、容量上限（最近使用的保留），以及多執行緒下的結果。
/// </summary>
public sealed class CalendarExpansionCacheTests
{
    private static readonly string DailyText = Text(Event("daily@example.com", "DTSTART:20261101T090000Z", "DTEND:20261101T100000Z", "RRULE:FREQ=DAILY", "SUMMARY:Daily"));

    /// <summary>記錄每一次展開的資源與時間範圍，展開本身交給真正的展開。</summary>
    private sealed class Recorder
    {
        private readonly Lock _gate = new();
        private readonly List<(long Resource, CalendarWindow Window)> _calls = [];

        public IReadOnlyList<(long Resource, CalendarWindow Window)> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public CalendarExpansionCache Cache(int capacity = CalendarExpansionCache.DefaultCapacity) => new(Expand, capacity);

        private CalendarResourceExpansion Expand(CalendarResourceSnapshot resource, CalendarWindow window, DateTimeZone zone, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _calls.Add((resource.Id.Value, window));
            }

            return CalendarResourceExpander.Expand(resource, window, zone, cancellationToken);
        }
    }

    private static IReadOnlyList<CalendarOccurrence> Get(CalendarExpansionCache cache, CalendarResourceSnapshot resource, string from, string to, DateTimeZone? zone = null) =>
        cache.GetOccurrences(resource, Window(from, to), zone ?? Utc, TestContext.Current.CancellationToken);

    [Fact]
    public void The_same_window_or_one_inside_the_padding_is_not_expanded_again()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();
        CalendarResourceSnapshot resource = Resource(DailyText);

        IReadOnlyList<CalendarOccurrence> first = Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> again = Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> nearby = Get(cache, resource, "2026-12-10T00:00:00Z", "2026-12-15T00:00:00Z");

        (long resourceId, CalendarWindow window) = Assert.Single(recorder.Calls);
        Assert.Equal((1L, Window("2026-11-24T00:00:00Z", "2026-12-15T00:00:00Z")), (resourceId, window));
        Assert.Equal(7, first.Count);
        Assert.Equal(first, again);
        Assert.Equal(5, nearby.Count);
    }

    [Fact]
    public void A_new_etag_new_text_new_addresses_or_another_zone_expands_again()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();
        string unsynced = DailyText.Replace("SUMMARY:Daily", "SUMMARY:Daily, changed here", StringComparison.Ordinal);

        Get(cache, Resource(DailyText), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, etag: "etag-2"), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> changed = Get(cache, Resource(unsynced, etag: "etag-2"), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(unsynced, etag: "etag-2", me: ["other@example.com"]), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(unsynced, etag: "etag-2", me: ["other@example.com"]), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z", Zone("Asia/Taipei"));
        Get(cache, Resource(unsynced, etag: "etag-2", me: ["other@example.com"]), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z", Zone("Asia/Taipei"));

        Assert.Equal(5, recorder.Calls.Count);
        Assert.Equal("Daily, changed here", Assert.Single(changed).Summary);
    }

    [Fact]
    public void Moving_to_an_adjacent_window_expands_only_the_missing_part()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();
        CalendarResourceSnapshot resource = Resource(DailyText);

        Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> later = Get(cache, resource, "2026-12-10T00:00:00Z", "2026-12-20T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> earlier = Get(cache, resource, "2026-11-15T00:00:00Z", "2026-11-26T00:00:00Z");

        Assert.Equal(
            [
                Window("2026-11-24T00:00:00Z", "2026-12-15T00:00:00Z"),
                Window("2026-12-15T00:00:00Z", "2026-12-27T00:00:00Z"),
                Window("2026-11-08T00:00:00Z", "2026-11-24T00:00:00Z"),
            ],
            recorder.Calls.Select(call => call.Window));
        Assert.Equal(10, later.Count);
        Assert.Equal(11, earlier.Count);
        Assert.Equal(later.Select(occurrence => occurrence.StartsAt).Order(), later.Select(occurrence => occurrence.StartsAt));
    }

    [Fact]
    public void An_occurrence_that_spans_both_parts_appears_once()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();
        CalendarResourceSnapshot resource = Resource(Text(Event("long@example.com", "DTSTART:20261210T000000Z", "DTEND:20261220T000000Z", "RRULE:FREQ=MONTHLY;COUNT=2")));

        Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");
        IReadOnlyList<CalendarOccurrence> spanning = Get(cache, resource, "2026-12-10T00:00:00Z", "2026-12-20T00:00:00Z");

        Assert.Equal(2, recorder.Calls.Count);
        CalendarOccurrence occurrence = Assert.Single(spanning);
        Assert.Equal(At("2026-12-10T00:00:00Z"), occurrence.StartsAt);
    }

    [Fact]
    public void A_window_far_from_the_expanded_range_replaces_it()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();
        CalendarResourceSnapshot resource = Resource(DailyText);

        Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");
        Get(cache, resource, "2027-06-01T00:00:00Z", "2027-06-08T00:00:00Z");
        Get(cache, resource, "2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z");

        Assert.Equal(
            [Window("2026-11-24T00:00:00Z", "2026-12-15T00:00:00Z"), Window("2027-05-25T00:00:00Z", "2027-06-15T00:00:00Z"), Window("2026-11-24T00:00:00Z", "2026-12-15T00:00:00Z")],
            recorder.Calls.Select(call => call.Window));
    }

    [Fact]
    public void Invalidating_a_resource_expands_it_again_and_leaves_the_others()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache();

        Get(cache, Resource(DailyText, id: 1), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 2), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        cache.Invalidate([new CalendarResourceId(1)]);
        Get(cache, Resource(DailyText, id: 1), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 2), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");

        Assert.Equal([1L, 2L, 1L], recorder.Calls.Select(call => call.Resource));
    }

    [Fact]
    public void Beyond_its_capacity_the_least_recently_used_resource_is_dropped()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache(capacity: 2);

        Get(cache, Resource(DailyText, id: 1), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 2), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 1), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 3), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 1), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");
        Get(cache, Resource(DailyText, id: 2), "2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z");

        Assert.Equal(2, cache.Count);
        Assert.Equal([1L, 2L, 3L, 2L], recorder.Calls.Select(call => call.Resource));
    }

    [Fact]
    public void The_default_capacity_is_two_thousand_resources()
    {
        var cache = new CalendarExpansionCache();

        for (int id = 1; id <= 2_050; id++)
        {
            cache.GetOccurrences(Resource(DailyText, id: id), Window("2026-12-01T00:00:00Z", "2026-12-02T00:00:00Z"), Utc, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2_000, cache.Count);
    }

    [Fact]
    public void Many_threads_asking_for_the_same_and_different_resources_get_the_same_occurrences()
    {
        var recorder = new Recorder();
        CalendarExpansionCache cache = recorder.Cache(capacity: 8);
        string[] windows = ["2026-12-01T00:00:00Z", "2026-12-20T00:00:00Z", "2027-02-01T00:00:00Z"];
        var results = new IReadOnlyList<CalendarOccurrence>[192];

        Parallel.For(0, results.Length, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken }, index =>
        {
            DateTimeOffset from = At(windows[index % windows.Length]);
            results[index] = cache.GetOccurrences(Resource(DailyText, id: (index % 12) + 1), new CalendarWindow(from, from.AddDays(3)), Utc, TestContext.Current.CancellationToken);
        });

        for (int index = 0; index < results.Length; index++)
        {
            DateTimeOffset from = At(windows[index % windows.Length]);
            Assert.Equal([from.AddHours(9), from.AddDays(1).AddHours(9), from.AddDays(2).AddHours(9)], results[index].Select(occurrence => occurrence.StartsAt));
        }

        Assert.True(cache.Count <= 8);
    }

    /// <summary>
    /// 每五分鐘一次的系列在補齊的範圍中超過一個視窗的上限：要求的那一天與之後要求的相鄰一天都得到它自己的上限，與直接展開那一天相同。
    /// </summary>
    [Fact]
    public void A_dense_series_cut_in_the_padding_still_fills_the_requested_window()
    {
        string hours = string.Join(',', Enumerable.Range(0, 24));
        string minutes = string.Join(',', Enumerable.Range(0, 12).Select(step => step * 5));
        CalendarResourceSnapshot dense = Resource(Text(Event("dense@example.com", "DTSTART:20261201T000000Z", $"RRULE:FREQ=DAILY;BYHOUR={hours};BYMINUTE={minutes}")));
        CalendarWindow day = Window("2026-12-10T00:00:00Z", "2026-12-11T00:00:00Z");

        CalendarWindow neighbour = Window("2026-12-15T00:00:00Z", "2026-12-16T00:00:00Z");
        var cache = new CalendarExpansionCache();

        IReadOnlyList<CalendarOccurrence> cached = cache.GetOccurrences(dense, day, Utc, TestContext.Current.CancellationToken);
        IReadOnlyList<CalendarOccurrence> cachedNeighbour = cache.GetOccurrences(dense, neighbour, Utc, TestContext.Current.CancellationToken);
        CalendarResourceExpansion direct = CalendarResourceExpander.Expand(dense, day, Utc, TestContext.Current.CancellationToken);
        CalendarResourceExpansion directNeighbour = CalendarResourceExpander.Expand(dense, neighbour, Utc, TestContext.Current.CancellationToken);

        Assert.Equal(288, cached.Count);
        Assert.Equal(direct.Occurrences.Select(occurrence => occurrence.StartsAt), cached.Select(occurrence => occurrence.StartsAt));
        Assert.Equal(288, cachedNeighbour.Count);
        Assert.Equal(directNeighbour.Occurrences.Select(occurrence => occurrence.StartsAt), cachedNeighbour.Select(occurrence => occurrence.StartsAt));
    }
}
