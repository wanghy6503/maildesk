using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Tests.SampleData;
using MailDesk.Infrastructure.Tests.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Expansion.ExpansionTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>
/// 發生的查詢：行事曆的篩選（全部、只顯示的、指定的）、排序、本機時區、背景執行與取消、資源失敗的隔離、改變的通知與快取的失效，
/// 以及衝突的查詢（擁有者是自己、沒有隱藏的行事曆，排除全天、空閒、取消、我已拒絕與指定的 UID，半開區間）。
/// </summary>
public sealed class CalendarOccurrenceQueryTests
{
    private static readonly CalendarId Work = new(1);
    private static readonly CalendarId Family = new(2);
    private static readonly CalendarId Shared = new(3);
    private static readonly CalendarId Hidden = new(4);

    /// <summary>行事曆清單：工作與家庭是自己的、共用的是別人的、隱藏的是自己的但隱藏。</summary>
    private sealed class FakeDirectory : ICalendarDirectory
    {
        public List<CalendarInfo> Calendars { get; } =
        [
            new(Work, new AccountId(1), "Work", null, false, false, CalendarOwnership.Mine),
            new(Family, new AccountId(1), "Family", "#336699", false, false, CalendarOwnership.Mine),
            new(Shared, new AccountId(1), "Shared", null, false, true, CalendarOwnership.Others),
            new(Hidden, new AccountId(1), "Hidden", null, true, false, CalendarOwnership.Mine),
        ];

        public event EventHandler? Changed;

        public Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInfo>>([.. Calendars]);

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>記憶體中的資源來源：傳回要求的行事曆中的所有資源，記錄要求的範圍；可以讓讀取同步地卡住直到取消。</summary>
    private sealed class FakeSource : ICalendarResourceSource
    {
        public List<CalendarResourceSnapshot> Resources { get; } = [];

        public List<(CalendarWindow Window, IReadOnlyCollection<CalendarId> Calendars)> Requests { get; } = [];

        public bool BlockUntilCancelled { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler<CalendarResourcesChangedEventArgs>? Changed;

        public Task<IReadOnlyList<CalendarResourceSnapshot>> GetOverlappingAsync(CalendarWindow window, IReadOnlyCollection<CalendarId> calendars, CancellationToken cancellationToken = default)
        {
            Requests.Add((window, [.. calendars]));
            Started.TrySetResult();
            if (BlockUntilCancelled)
            {
                // 同步地卡住：查詢若在呼叫端的執行緒上進行，呼叫本身就不會返回
                cancellationToken.WaitHandle.WaitOne();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return Task.FromResult<IReadOnlyList<CalendarResourceSnapshot>>([.. Resources.Where(resource => calendars.Contains(resource.Calendar))]);
        }

        public void Add(long id, CalendarId calendar, params string[] lines) =>
            Resources.Add(Resource(Text(lines), id: id, calendar: calendar.Value));

        public void RaiseChanged(params long[] resources) => Changed?.Invoke(this, new CalendarResourcesChangedEventArgs([.. resources.Select(id => new CalendarResourceId(id))]));
    }

    private static CalendarOccurrenceQuery Query(FakeSource source, FakeDirectory directory, TimeProvider? time = null, CalendarExpansionCache? cache = null, ILogger<CalendarOccurrenceQuery>? logger = null) =>
        new(source, directory, cache ?? new CalendarExpansionCache(), time ?? new FixedTimeProvider(At("2026-12-01T00:00:00Z"), TimeZoneInfo.Utc), logger ?? NullLogger<CalendarOccurrenceQuery>.Instance);

    private static Task<IReadOnlyList<CalendarOccurrence>> Occurrences(CalendarOccurrenceQuery query, CalendarOccurrenceFilter filter, string from = "2026-12-01T00:00:00Z", string to = "2026-12-08T00:00:00Z") =>
        query.GetOccurrencesAsync(Window(from, to), filter, TestContext.Current.CancellationToken);

    /// <summary>每個行事曆一個事件：12 月 2 日 9 點（UTC），標題是行事曆的名稱。</summary>
    private static (FakeSource Source, FakeDirectory Directory) OnePerCalendar()
    {
        var source = new FakeSource();
        foreach ((long id, CalendarId calendar, string name) in new[] { (1L, Work, "Work"), (2L, Family, "Family"), (3L, Shared, "Shared"), (4L, Hidden, "Hidden") })
        {
            source.Add(id, calendar, Event($"{name.ToLowerInvariant()}@example.com", "DTSTART:20261202T090000Z", "DTEND:20261202T100000Z", $"SUMMARY:{name}"));
        }

        return (source, new FakeDirectory());
    }

    [Fact]
    public async Task Visible_calendars_are_listed_hidden_ones_only_when_asked_and_specific_ones_when_named()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        using CalendarOccurrenceQuery query = Query(source, directory);

        IReadOnlyList<CalendarOccurrence> visible = await Occurrences(query, CalendarOccurrenceFilter.Visible);
        IReadOnlyList<CalendarOccurrence> all = await Occurrences(query, new CalendarOccurrenceFilter(IncludeHidden: true));
        IReadOnlyList<CalendarOccurrence> named = await Occurrences(query, new CalendarOccurrenceFilter([Family, Hidden, new CalendarId(99)]));
        IReadOnlyList<CalendarOccurrence> namedWithHidden = await Occurrences(query, new CalendarOccurrenceFilter([Family, Hidden], IncludeHidden: true));

        Assert.Equal(["Family", "Shared", "Work"], visible.Select(occurrence => occurrence.Summary));
        Assert.Equal(["Family", "Hidden", "Shared", "Work"], all.Select(occurrence => occurrence.Summary));
        Assert.Equal(["Family"], named.Select(occurrence => occurrence.Summary));
        Assert.Equal(["Family", "Hidden"], namedWithHidden.Select(occurrence => occurrence.Summary));
        Assert.Equal([1L, 2L, 3L], source.Requests[0].Calendars.Select(calendar => calendar.Value).Order());
        Assert.Equal(Window("2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z"), source.Requests[0].Window);
    }

    [Fact]
    public async Task Occurrences_of_all_resources_are_sorted_by_start_then_end_then_title()
    {
        var source = new FakeSource();
        source.Add(1, Work, Event("b@example.com", "DTSTART:20261202T090000Z", "DTEND:20261202T110000Z", "SUMMARY:B long"));
        source.Add(2, Family, Event("c@example.com", "DTSTART:20261202T080000Z", "DTEND:20261202T090000Z", "SUMMARY:C early"));
        source.Add(3, Work, Event("d@example.com", "DTSTART:20261202T090000Z", "DTEND:20261202T100000Z", "SUMMARY:D short"));
        source.Add(4, Shared, Event("a@example.com", "DTSTART:20261202T090000Z", "DTEND:20261202T100000Z", "SUMMARY:A short"));
        using CalendarOccurrenceQuery query = Query(source, new FakeDirectory());

        IReadOnlyList<CalendarOccurrence> occurrences = await Occurrences(query, CalendarOccurrenceFilter.Visible);

        Assert.Equal(["C early", "A short", "D short", "B long"], occurrences.Select(occurrence => occurrence.Summary));
        Assert.Equal([2L, 4L, 3L, 1L], occurrences.Select(occurrence => occurrence.Resource.Value));
        Assert.Equal([Family, Shared, Work, Work], occurrences.Select(occurrence => occurrence.Calendar));
    }

    [Fact]
    public async Task Floating_and_all_day_events_are_read_in_the_local_zone_of_the_time_provider()
    {
        var source = new FakeSource();
        source.Add(1, Work, Event("floating@example.com", "DTSTART:20261202T090000", "DTEND:20261202T100000"));
        source.Add(2, Work, Event("day@example.com", "DTSTART;VALUE=DATE:20261203"));
        using CalendarOccurrenceQuery query = Query(source, new FakeDirectory(), FixedTimeProvider.At(2026, 12, 1, 9, 0));

        IReadOnlyList<CalendarOccurrence> occurrences = await Occurrences(query, CalendarOccurrenceFilter.Visible);

        Assert.Equal([At("2026-12-02T01:00:00Z"), At("2026-12-02T16:00:00Z")], occurrences.Select(occurrence => occurrence.StartsAt));
        Assert.Equal(TimeSpan.FromHours(8), occurrences[0].StartsAt.Offset);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_query_runs_off_the_calling_thread_and_stops_when_cancelled()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        source.BlockUntilCancelled = true;
        using CalendarOccurrenceQuery query = Query(source, directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<IReadOnlyList<CalendarOccurrence>> pending = query.GetOccurrencesAsync(Window("2026-12-01T00:00:00Z", "2026-12-08T00:00:00Z"), CalendarOccurrenceFilter.Visible, cancellation.Token);
        await source.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        bool completedBeforeCancelling = pending.IsCompleted;
        await cancellation.CancelAsync();

        Assert.False(completedBeforeCancelling);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task An_empty_or_inverted_window_returns_nothing_without_reading_the_source()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        using CalendarOccurrenceQuery query = Query(source, directory);

        Assert.Empty(await Occurrences(query, CalendarOccurrenceFilter.Visible, "2026-12-08T00:00:00Z", "2026-12-01T00:00:00Z"));
        Assert.Empty(await query.FindConflictsAsync(Window("2026-12-02T09:00:00Z", "2026-12-02T09:00:00Z"), new CalendarConflictCriteria(null), TestContext.Current.CancellationToken));
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task A_resource_that_fails_to_expand_is_left_out_logged_by_its_identifier_and_the_others_are_shown()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        source.Add(5, Work, "not a calendar");
        var cache = new CalendarExpansionCache(
            (resource, window, zone, cancellationToken) => resource.Id.Value == 2 ? throw new InvalidOperationException("secret content") : CalendarResourceExpander.Expand(resource, window, zone, cancellationToken),
            CalendarExpansionCache.DefaultCapacity);
        var logger = new RecordingLogger<CalendarOccurrenceQuery>();
        using CalendarOccurrenceQuery query = Query(source, directory, cache: cache, logger: logger);

        IReadOnlyList<CalendarOccurrence> occurrences = await Occurrences(query, CalendarOccurrenceFilter.Visible);

        Assert.Equal(["Shared", "Work"], occurrences.Select(occurrence => occurrence.Summary));
        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("2", message, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_changed_resource_is_expanded_again_and_the_change_is_announced()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        int expansions = 0;
        var cache = new CalendarExpansionCache(
            (resource, window, zone, cancellationToken) =>
            {
                Interlocked.Increment(ref expansions);
                return CalendarResourceExpander.Expand(resource, window, zone, cancellationToken);
            },
            CalendarExpansionCache.DefaultCapacity);
        using CalendarOccurrenceQuery query = Query(source, directory, cache: cache);
        int announced = 0;
        query.Changed += (_, _) => Interlocked.Increment(ref announced);

        await Occurrences(query, CalendarOccurrenceFilter.Visible);
        await Occurrences(query, CalendarOccurrenceFilter.Visible);
        source.RaiseChanged(1);
        await Occurrences(query, CalendarOccurrenceFilter.Visible);
        directory.RaiseChanged();

        Assert.Equal(4, expansions);
        Assert.Equal(2, announced);
    }

    /// <summary>同步把資源原封不動地重新寫入（版本與原文相同）時不重新展開；展開讀取的值（我的位址）改變時才重新展開。</summary>
    [Fact]
    public async Task Resources_saved_again_unchanged_are_not_expanded_again_but_new_addresses_are()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        int expansions = 0;
        var cache = new CalendarExpansionCache(
            (resource, window, zone, cancellationToken) =>
            {
                Interlocked.Increment(ref expansions);
                return CalendarResourceExpander.Expand(resource, window, zone, cancellationToken);
            },
            CalendarExpansionCache.DefaultCapacity);
        using CalendarOccurrenceQuery query = Query(source, directory, cache: cache);

        await Occurrences(query, CalendarOccurrenceFilter.Visible);
        List<CalendarResourceSnapshot> copies = [.. source.Resources.Select(resource => resource with { Text = new string(resource.Text.AsSpan()) })];
        source.Resources.Clear();
        source.Resources.AddRange(copies);
        await Occurrences(query, CalendarOccurrenceFilter.Visible);
        source.Resources[0] = source.Resources[0] with { MyAddresses = ["other@example.com"] };
        await Occurrences(query, CalendarOccurrenceFilter.Visible);

        Assert.Equal(4, expansions);
    }

    [Fact]
    public void Disposing_stops_listening_to_changes()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        CalendarOccurrenceQuery query = Query(source, directory);
        int announced = 0;
        query.Changed += (_, _) => announced++;

        query.Dispose();
        source.RaiseChanged(1);
        directory.RaiseChanged();

        Assert.Equal(0, announced);
    }

    [Fact]
    public void The_registration_provides_the_spans_and_the_query()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICalendarResourceSource>(new FakeSource());
        services.AddSingleton<ICalendarDirectory>(new FakeDirectory());

        services.AddCalendarExpansion();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<CalendarSeriesSpans>(provider.GetRequiredService<ICalendarSeriesSpans>());
        Assert.IsType<CalendarOccurrenceQuery>(provider.GetRequiredService<ICalendarOccurrenceQuery>());
        Assert.Same(provider.GetRequiredService<ICalendarOccurrenceQuery>(), provider.GetRequiredService<ICalendarOccurrenceQuery>());
    }

    // 衝突：時段是 2026 年 3 月 2 日（星期一）14:30–15:30（UTC），我是 brian@example.com

    private static readonly CalendarWindow Slot = Window("2026-03-02T14:30:00Z", "2026-03-02T15:30:00Z");

    private static string[] Busy(string uid, params string[] lines) =>
    [
        "BEGIN:VEVENT", $"UID:{uid}", "DTSTAMP:20260101T000000Z", .. lines, "END:VEVENT",
    ];

    private static string[] Meeting(string summary = "Busy", string start = "20260302T140000Z", string end = "20260302T150000Z", string uid = "meeting@example.com", params string[] extra) =>
        Busy(uid, [$"DTSTART:{start}", $"DTEND:{end}", $"SUMMARY:{summary}", .. extra]);

    private static async Task<IReadOnlyList<CalendarOccurrence>> Conflicts(CalendarWindow slot, string? excludedUid, params string[][] resources)
    {
        var source = new FakeSource();
        for (int index = 0; index < resources.Length; index++)
        {
            source.Resources.Add(Resource(Text(resources[index]), id: index + 1, calendar: Work.Value, me: ["brian@example.com"]));
        }

        using CalendarOccurrenceQuery query = Query(source, new FakeDirectory());
        return await query.FindConflictsAsync(slot, new CalendarConflictCriteria(excludedUid), TestContext.Current.CancellationToken);
    }

    private static Task<IReadOnlyList<CalendarOccurrence>> Conflicts(params string[][] resources) => Conflicts(Slot, null, resources);

    [Fact]
    public async Task An_event_that_overlaps_the_slot_is_a_conflict()
    {
        CalendarOccurrence conflict = Assert.Single(await Conflicts(Meeting("Standup")));

        Assert.Equal(("Standup", At("2026-03-02T14:00:00Z")), (conflict.Summary, conflict.StartsAt));
    }

    [Fact]
    public async Task Events_that_touch_the_slot_back_to_back_are_not_conflicts()
    {
        Assert.Empty(await Conflicts(Meeting(start: "20260302T133000Z", end: "20260302T143000Z")));
        Assert.Empty(await Conflicts(Meeting(start: "20260302T153000Z", end: "20260302T163000Z")));
    }

    [Fact]
    public async Task An_event_inside_the_slot_or_one_that_swallows_it_is_a_conflict()
    {
        Assert.Single(await Conflicts(Meeting(start: "20260302T144500Z", end: "20260302T150000Z")));
        Assert.Single(await Conflicts(Meeting(start: "20260302T120000Z", end: "20260302T180000Z")));
    }

    [Fact]
    public async Task Free_cancelled_and_declined_events_are_not_conflicts()
    {
        Assert.Empty(await Conflicts(Meeting(extra: "TRANSP:TRANSPARENT")));
        Assert.Empty(await Conflicts(Meeting(extra: "STATUS:CANCELLED")));
        Assert.Empty(await Conflicts(Meeting(extra: "ATTENDEE;PARTSTAT=DECLINED:mailto:brian@example.com")));
    }

    [Fact]
    public async Task Accepted_and_unanswered_meetings_and_someone_elses_decline_are_still_conflicts()
    {
        Assert.Single(await Conflicts(Meeting(extra: "ATTENDEE;PARTSTAT=ACCEPTED:mailto:brian@example.com")));
        Assert.Single(await Conflicts(Meeting(extra: "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:brian@example.com")));
        Assert.Single(await Conflicts(Meeting(extra: "ATTENDEE;PARTSTAT=DECLINED:mailto:someone@example.com")));
    }

    [Fact]
    public async Task The_event_being_checked_is_excluded_by_its_uid()
    {
        Assert.Empty(await Conflicts(Slot, "the-invite@example.com", Meeting(uid: "the-invite@example.com")));
        Assert.Single(await Conflicts(Slot, "THE-INVITE@example.com", Meeting(uid: "the-invite@example.com")));
    }

    [Fact]
    public async Task An_all_day_event_is_not_a_conflict()
    {
        Assert.Empty(await Conflicts(Busy("vacation@example.com", "DTSTART;VALUE=DATE:20260302", "DTEND;VALUE=DATE:20260303", "SUMMARY:Vacation")));
    }

    private static string[] WeeklySync(params string[] extra) =>
        Meeting("Weekly Sync", "20260223T140000Z", "20260223T150000Z", "series@example.com", ["RRULE:FREQ=WEEKLY;COUNT=10", .. extra]);

    [Fact]
    public async Task Only_the_occurrence_of_a_series_that_falls_in_the_slot_is_a_conflict()
    {
        CalendarOccurrence conflict = Assert.Single(await Conflicts(WeeklySync()));

        Assert.Equal(At("2026-03-02T14:00:00Z"), conflict.StartsAt);
        Assert.Empty(await Conflicts(Window("2026-03-03T14:30:00Z", "2026-03-03T15:30:00Z"), null, WeeklySync()));
    }

    [Fact]
    public async Task An_excluded_occurrence_of_a_series_is_not_a_conflict()
    {
        Assert.Empty(await Conflicts(WeeklySync("EXDATE:20260302T140000Z")));
    }

    [Fact]
    public async Task An_exception_stored_beside_the_series_is_reported_once()
    {
        Assert.Single(await Conflicts([.. WeeklySync(), .. Busy("series@example.com", "RECURRENCE-ID:20260302T140000Z", "DTSTART:20260302T140000Z", "DTEND:20260302T150000Z", "SUMMARY:Weekly Sync")]));
    }

    [Fact]
    public async Task Conflicts_are_sorted_by_start()
    {
        IReadOnlyList<CalendarOccurrence> conflicts = await Conflicts(
            Meeting("Later", "20260302T151500Z", "20260302T160000Z", "later@example.com"),
            Meeting("Earlier", "20260302T140000Z", "20260302T150000Z", "earlier@example.com"));

        Assert.Equal(["Earlier", "Later"], conflicts.Select(conflict => conflict.Summary));
    }

    [Fact]
    public async Task An_unparseable_calendar_entry_is_skipped()
    {
        IReadOnlyList<CalendarOccurrence> conflicts = await Conflicts(["this is not a calendar"], Meeting("Standup"));

        Assert.Equal(["Standup"], conflicts.Select(conflict => conflict.Summary));
    }

    [Fact]
    public async Task Only_my_own_visible_calendars_are_checked_for_conflicts()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        using CalendarOccurrenceQuery query = Query(source, directory);

        IReadOnlyList<CalendarOccurrence> conflicts = await query.FindConflictsAsync(Window("2026-12-02T09:30:00Z", "2026-12-02T10:30:00Z"), new CalendarConflictCriteria(null), TestContext.Current.CancellationToken);

        Assert.Equal(["Family", "Work"], conflicts.Select(conflict => conflict.Summary));
        Assert.Equal([1L, 2L], source.Requests.Single().Calendars.Select(calendar => calendar.Value).Order());
    }

    [Fact]
    public async Task A_conflict_check_with_an_unknown_ownership_calendar_leaves_it_out()
    {
        (FakeSource source, FakeDirectory directory) = OnePerCalendar();
        directory.Calendars[0] = directory.Calendars[0] with { Ownership = CalendarOwnership.Unknown };
        using CalendarOccurrenceQuery query = Query(source, directory);

        IReadOnlyList<CalendarOccurrence> conflicts = await query.FindConflictsAsync(Window("2026-12-02T09:30:00Z", "2026-12-02T10:30:00Z"), new CalendarConflictCriteria(null), TestContext.Current.CancellationToken);

        Assert.Equal(["Family"], conflicts.Select(conflict => conflict.Summary));
    }
}
