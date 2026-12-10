using System.Text.RegularExpressions;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 事件的建立、讀出與檢查：新事件立即顯示、以亂數的資源名稱與 <c>UID</c> 用 <c>If-None-Match: *</c> 送出、記住上次建立的行事曆；
/// 讀出的角色、上限與尚未同步；沒有開啟同步、唯讀的行事曆、本機的顯示已不是看到的值、看到的值與改成的值相同。
/// </summary>
public sealed partial class CalendarEditingServiceTests
{
    /// <summary>每天 10:00（UTC）共 7 次的系列，第三次（12-09）起以 <c>THISANDFUTURE</c> 改到 12:00；沒有主辦人（我是主辦人）。</summary>
    private const string DailyWithRange =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\n"
        + "BEGIN:VEVENT\r\nUID:daily\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20261207T100000Z\r\nDTEND:20261207T110000Z\r\nRRULE:FREQ=DAILY;COUNT=7\r\nSUMMARY:Daily\r\nEND:VEVENT\r\n"
        + "BEGIN:VEVENT\r\nUID:daily\r\nDTSTAMP:20261201T000000Z\r\nRECURRENCE-ID;RANGE=THISANDFUTURE:20261209T100000Z\r\nDTSTART:20261209T120000Z\r\nDTEND:20261209T130000Z\r\nSUMMARY:Daily\r\nEND:VEVENT\r\n"
        + "END:VCALENDAR\r\n";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_event_shows_here_at_once_and_is_sent_with_if_none_match_under_random_names()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));

        CalendarEventEditResult created = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, created.Outcome);
        Assert.NotNull(created.UndoEntry);
        Assert.True(fixture.Editing.CanUndo);
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.True(await fixture.Writes.HasUnsyncedChangesAsync(created.Resource!.Value, _cancellationToken));
        Assert.Equal("create", fixture.Scalar<string>("SELECT kind FROM calendar_change"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal("*", put.Header("If-None-Match"));
        string name = OnlyName(work);
        Assert.Matches(ResourceName(), name);
        string uid = Assert.Single(Lines(Content(work, name), "UID:"))["UID:".Length..];
        Assert.Matches(EventUid(), uid);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(work.Resources[name].ETag, fixture.Scalar<string>("SELECT etag FROM calendar_resource"));
        Assert.False(await fixture.Writes.HasUnsyncedChangesAsync(created.Resource.Value, _cancellationToken));
    }

    [Fact]
    public async Task An_all_day_series_ending_in_utc_ends_for_editing_on_the_local_day_the_view_shows_last()
    {
        // 截止 2026-12-10 16:00 UTC 是台北的 12 月 11 日 00:00：檢視列到 11 日，編輯也讀到 11 日、可以編輯那一次
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(
            work,
            "holiday.ics",
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:holiday\r\nDTSTAMP:20261201T000000Z\r\n"
            + "DTSTART;VALUE=DATE:20261201\r\nDTEND;VALUE=DATE:20261202\r\nRRULE:FREQ=DAILY;UNTIL=20261210T160000Z\r\nSUMMARY:Holiday\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        await using var fixture = new CalendarFixture(server, time: new TaipeiTime());
        await fixture.EnableAndSyncAsync();
        var resource = new CalendarResourceId(fixture.Scalar<long>("SELECT id FROM calendar_resource"));
        CalendarTime last = CalendarTime.OnDate(new DateOnly(2026, 12, 11));

        EditableCalendarEvent? loaded = await fixture.Editing.LoadAsync(resource, last, _cancellationToken);

        Assert.NotNull(loaded);
        Assert.Equal(last, loaded.Fields.Recurrence!.Until);
        Assert.Null(await fixture.Editing.LoadAsync(resource, CalendarTime.OnDate(new DateOnly(2026, 12, 12)), _cancellationToken));
    }

    [Fact]
    public async Task The_calendar_an_event_was_last_created_in_becomes_the_default()
    {
        var server = new FakeCalDav();
        server.AddCalendar("a-home");
        server.AddCalendar("b-work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        IReadOnlyList<CalendarInfo> calendars = await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken);
        Assert.Equal(2, calendars.Count);
        CalendarId first = (await fixture.Editing.GetDefaultCalendarAsync(_cancellationToken))!.Value;
        CalendarId other = Assert.Single(calendars, calendar => calendar.Id != first).Id;

        await fixture.Editing.CreateAsync(new CalendarCreateRequest(other, NewFields("Lunch")), _cancellationToken);

        Assert.Equal(calendars[0].Id, first);
        Assert.Equal(other, await fixture.Editing.GetDefaultCalendarAsync(_cancellationToken));
    }

    [Fact]
    public async Task Loading_tells_the_role_the_limits_and_whether_the_event_has_unsynced_changes()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        server.Put(work, "invited.ics", CalendarTesting.Event("invited", "Review"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        EditableCalendarEvent mine = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        EditableCalendarEvent invited = await LoadAsync(fixture, Resource(fixture, "invited.ics"));

        Assert.Equal((CalendarEventRole.Organizer, false, 5, false, "Planning"), (mine.Role, mine.IsRecurring, mine.MaxAlarms, mine.HasUnsyncedChange, mine.Fields.Summary));
        Assert.Equal(CalendarEventRole.Guest, invited.Role);

        await fixture.Editing.UpdateAsync(Update(mine, fields => fields with { Summary = "Planning (moved)" }), _cancellationToken);
        Assert.True((await LoadAsync(fixture, mine.Resource)).HasUnsyncedChange);
    }

    [Fact]
    public async Task An_edit_is_refused_when_the_display_here_no_longer_has_the_seen_value()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        // 另一個用戶端改了標題，同步在使用者儲存之前取得它
        server.Put(work, "mine.ics", Personal("mine", "Their title"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        CalendarEventEditResult result = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "My title" }), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.EventNotFound, result.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.False(fixture.Editing.CanUndo);
    }

    [Fact]
    public async Task Seen_and_changed_values_that_are_the_same_change_nothing()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        CalendarEventEditResult result = await fixture.Editing.UpdateAsync(Update(target, fields => fields), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.NoChange, result.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task An_account_whose_calendar_sync_is_off_is_not_syncing()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken));
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        // 同步的設定是關閉的，行事曆還在（例如設定由較新的版本寫入而讀不懂）：不排入任何寫入
        Dapper.SqlMapper.Execute(fixture.Storage.Connection, "UPDATE account SET calendar_sync = '{}'");

        Assert.Equal(CalendarEditOutcome.NotSyncing, (await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("New")), _cancellationToken)).Outcome);
        Assert.Equal(CalendarEditOutcome.NotSyncing, (await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Changed" }), _cancellationToken)).Outcome);
        Assert.Equal(CalendarEditOutcome.NotSyncing, (await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken)).Outcome);
        Assert.Empty(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Read_only_calendars_and_calendars_removed_by_turning_sync_off_are_refused()
    {
        var server = new FakeCalDav();
        FakeCalendar locked = server.AddCalendar("locked");
        locked.ReadOnly = true;
        server.Put(locked, "a.ics", Personal("a", "Locked"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken));
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "a.ics"));

        CalendarEventEditResult create = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("New")), _cancellationToken);
        CalendarEventEditResult update = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Changed" }), _cancellationToken);

        Assert.Equal(CalendarEventRole.ReadOnly, target.Role);
        Assert.Equal(CalendarEditOutcome.CalendarNotWritable, create.Outcome);
        Assert.Equal(CalendarEditOutcome.CalendarNotWritable, update.Outcome);
        Assert.Empty(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        Assert.Null(await fixture.Editing.GetDefaultCalendarAsync(_cancellationToken));

        // 關閉同步會刪除行事曆與資源：之後的要求找不到它們
        await fixture.Sync.DisableAsync(fixture.Account, _cancellationToken);
        Assert.Equal(CalendarEditOutcome.CalendarNotWritable, (await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("New")), _cancellationToken)).Outcome);
        Assert.Equal(CalendarEditOutcome.EventNotFound, (await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Changed" }), _cancellationToken)).Outcome);
    }

    [Fact]
    public async Task A_guest_may_change_alarms_but_not_the_title()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "invited.ics", CalendarTesting.Event("invited", "Review"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "invited.ics"));

        CalendarEventEditResult title = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        CalendarEventEditResult alarms = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-15))] }), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.NotAllowed, title.Outcome);
        Assert.Equal(CalendarEditOutcome.Queued, alarms.Outcome);
        string stored = Content(work, "invited.ics");
        Assert.Single(Lines(stored, "TRIGGER"));
        Assert.Equal(0, Sequence(stored));
        Assert.Contains("DTSTAMP:20261201T000000Z", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_series_rescheduled_from_one_occurrence_on_keeps_its_time_for_all_occurrences_and_moves_one_from_the_time_it_shows()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "daily.ics", DailyWithRange);
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarResourceId resource = Resource(fixture, "daily.ics");
        EditableCalendarEvent fourth = await LoadAsync(fixture, resource, At("2026-12-10T10:00:00Z"));
        Assert.True(fourth.SeriesTimesLocked);
        Assert.False(fourth.IsFirstOccurrence);
        Assert.Equal(At("2026-12-10T12:00:00Z"), fourth.Fields.Start);
        static CalendarEventFields Later(CalendarEventFields fields) => fields with
        {
            Start = CalendarTime.At(fields.Start.Instant!.Value.AddHours(1)),
            End = CalendarTime.At(fields.End.Instant!.Value.AddHours(1)),
        };

        CalendarEventEditResult all = await fixture.Editing.UpdateAsync(Update(fourth, Later), _cancellationToken);
        CalendarEventEditResult following = await fixture.Editing.UpdateAsync(Update(fourth, Later, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.ScopeNotAvailable, all.Outcome);
        Assert.Equal(CalendarEditOutcome.ScopeNotAvailable, following.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));

        CalendarEventEditResult one = await fixture.Editing.UpdateAsync(Update(fourth, Later, CalendarEditScope.ThisOccurrence), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, one.Outcome);
        Assert.Equal(At("2026-12-10T13:00:00Z"), (await LoadAsync(fixture, resource, At("2026-12-10T10:00:00Z"))).Fields.Start);
        Assert.Equal(At("2026-12-09T12:00:00Z"), (await LoadAsync(fixture, resource, At("2026-12-09T10:00:00Z"))).Fields.Start);
        Assert.Equal(At("2026-12-11T12:00:00Z"), (await LoadAsync(fixture, resource, At("2026-12-11T10:00:00Z"))).Fields.Start);
        string stored = Content(work, "daily.ics");
        Assert.Equal(["RECURRENCE-ID;RANGE=THISANDFUTURE:20261209T100000Z", "RECURRENCE-ID:20261210T100000Z"], Lines(stored, "RECURRENCE-ID"));
        Assert.Contains("DTSTART:20261210T130000Z", Lines(stored, "DTSTART"));
    }

    [Fact]
    public async Task The_occurrence_where_a_reschedule_starts_changes_and_is_deleted_only_with_the_scopes_that_keep_the_later_ones()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "daily.ics", DailyWithRange);
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarResourceId resource = Resource(fixture, "daily.ics");
        EditableCalendarEvent third = await LoadAsync(fixture, resource, At("2026-12-09T10:00:00Z"));
        EditableCalendarEvent fifth = await LoadAsync(fixture, resource, At("2026-12-11T10:00:00Z"));
        Assert.True(third.ThisOccurrenceLocked);
        Assert.False(fifth.ThisOccurrenceLocked);

        CalendarEventEditResult onlyThis = await fixture.Editing.UpdateAsync(Update(third, fields => fields with { Location = "Room 9" }, CalendarEditScope.ThisOccurrence), _cancellationToken);
        CalendarEventEditResult deleteThis = await fixture.Editing.DeleteAsync(Delete(third, CalendarEditScope.ThisOccurrence), _cancellationToken);
        CalendarEventEditResult following = await fixture.Editing.UpdateAsync(Update(fifth, fields => fields with { Location = "Room 9" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.ScopeNotAvailable, onlyThis.Outcome);
        Assert.Equal(CalendarEditOutcome.ScopeNotAvailable, deleteThis.Outcome);
        Assert.Equal(CalendarEditOutcome.ScopeNotAvailable, following.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));

        CalendarEventEditResult all = await fixture.Editing.UpdateAsync(Update(third, fields => fields with { Location = "Room 9" }), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, all.Outcome);
        EditableCalendarEvent later = await LoadAsync(fixture, resource, At("2026-12-12T10:00:00Z"));
        Assert.Equal(("Room 9", At("2026-12-12T12:00:00Z")), (later.Fields.Location, later.Fields.Start));
        Assert.Equal(["RECURRENCE-ID;RANGE=THISANDFUTURE:20261209T100000Z"], Lines(Content(work, "daily.ics"), "RECURRENCE-ID"));
    }

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\.ics$")]
    private static partial Regex ResourceName();

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}@maildesk$")]
    private static partial Regex EventUid();

    /// <summary>本機時區是台北的系統時間。</summary>
    private sealed class TaipeiTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time");
    }
}
