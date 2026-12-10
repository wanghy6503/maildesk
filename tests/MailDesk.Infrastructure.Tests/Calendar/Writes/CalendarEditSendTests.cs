using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Restore;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 修改的送出與衝突：以 <c>If-Match</c> 在最後確認的原文上寫入、只改動需要的行；同步先取回他人修改同一個欄位的新版本時沒有任何寫入送出、
/// 意圖已分歧並記下欄位；他人修改其他欄位時兩邊都保留；寫入成功但讀不回來時下一輪是早已套用（不送出、序號不再遞增、寄出寫入之前記的邀請），
/// 同一個資源之後的意圖也等到下一輪；412 之後讀回並重新套用；403 時回到伺服器的版本；伺服器上已刪除時目標已不存在；還原後的暫停期間不送出。
/// </summary>
public sealed class CalendarEditSendTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_edit_is_written_with_if_match_on_the_last_confirmed_content_and_changes_only_the_lines_it_must()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        string etag = server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Planning (moved)" }), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Equal("Planning (moved)", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(etag, fixture.Scalar<string>("SELECT base_etag FROM calendar_change"));
        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT");

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(etag, put.Header("If-Match"));
        string stored = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Planning (moved)"], Lines(stored, "SUMMARY"));
        Assert.Equal(["X-OTHER-CLIENT;KEEP=yes:keep me"], Lines(stored, "X-OTHER-CLIENT"));
        Assert.Equal(["LOCATION:Room 1"], Lines(stored, "LOCATION"));
        Assert.Equal(1, Sequence(stored));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task When_sync_first_brings_another_change_to_the_same_field_nothing_is_sent_and_the_edit_diverges()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 另一個用戶端在送出之前改了同一個欄位；這一輪的同步先取回它，沒有 412 也要發現
        server.Put(work, "mine.ics", Personal("mine", "Theirs"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method is "PUT" or "DELETE");
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteKind.Edit, CalendarWriteProblemReason.Diverged, "Planning"), (problem.Kind, problem.Reason, problem.Summary));
        Assert.Equal([CalendarEditableField.Summary], problem.DivergedFields);
        Assert.Equal("Theirs", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.False(await fixture.Writes.HasUnsyncedChangesAsync(target.Resource, _cancellationToken));
    }

    [Fact]
    public async Task Another_clients_change_to_another_field_is_kept_when_the_edit_is_written()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        server.Put(work, "mine.ics", Personal("mine", "Planning", location: "Room 7"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        string stored = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Mine"], Lines(stored, "SUMMARY"));
        Assert.Equal(["LOCATION:Room 7"], Lines(stored, "LOCATION"));
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }

    [Fact]
    public async Task A_write_that_succeeded_but_could_not_be_read_back_is_already_applied_on_the_next_round()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 伺服器保存了寫入，但回應沒有可用的版本，讀回又暫時失敗
        bool written = false;
        bool readFailed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !written)
            {
                written = true;
                server.Put(work, "mine.ics", request.Body!);
                return Replies.Status(204);
            }

            if (request.Method == "GET" && written && !readFailed)
            {
                readFailed = true;
                return Replies.Status(503);
            }

            return null;
        };
        CalendarSyncStatus first = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(CalendarSyncState.Waiting, first.State);
        Assert.Equal(1, fixture.Count("calendar_change"));
        Assert.Equal("awaiting_write", fixture.Scalar<string>("SELECT state FROM calendar_invitation"));
        int sequence = Sequence(Content(work, "mine.ics"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        // 早已套用：不再寫入、序號不再遞增；寫入之前記的邀請改為待寄，只有一份
        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(1, sequence);
        Assert.Equal(sequence, Sequence(Content(work, "mine.ics")));
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Single(planner.Inputs);
        Assert.Equal("pending", fixture.Scalar<string>("SELECT group_concat(state) FROM calendar_invitation"));
        Assert.Equal("Mine", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
    }

    [Fact]
    public async Task Moving_all_occurrences_by_exactly_the_interval_is_not_applied_twice_when_the_write_could_not_be_read_back()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent second = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-14T09:00:00Z"));

        // 以所有的發生把 12-14 那一次往後移 7 天（剛好是重複的間隔）：系列的開始從 12-07 移到 12-14
        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(
            Update(second, fields => fields with { Start = At("2026-12-21T09:00:00Z"), End = At("2026-12-21T10:00:00Z") }),
            _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Equal(At("2026-12-07T09:00:00Z"), CalendarEditIntents.ReadEdit(fixture.Scalar<string>("SELECT payload FROM calendar_change")).SeriesStart);

        bool written = false;
        bool readFailed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !written)
            {
                written = true;
                server.Put(work, "weekly.ics", request.Body!);
                return Replies.Status(204);
            }

            if (request.Method == "GET" && written && !readFailed)
            {
                readFailed = true;
                return Replies.Status(503);
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(["DTSTART:20261214T090000Z"], Lines(Content(work, "weekly.ics"), "DTSTART"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(["DTSTART:20261214T090000Z"], Lines(Content(work, "weekly.ics"), "DTSTART"));
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }

    [Fact]
    public async Task A_later_intent_on_the_same_resource_waits_while_a_write_could_not_be_read_back()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        CalendarEventEditResult created = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        EditableCalendarEvent target = await LoadAsync(fixture, created.Resource!.Value);
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Location = "Room 2" }), _cancellationToken);

        // 建立成功而沒有可用的版本，讀回時伺服器回 404：建立的意圖留到下一輪，之後的修改也不能在還沒有版本的資源上判斷
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && request.Header("If-None-Match") == "*")
            {
                server.Put(work, request.Uri.Segments[^1], request.Body!);
                return Replies.Status(201);
            }

            return request.Method == "GET" ? Replies.Status(404) : null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(2, fixture.Scalar<long>("SELECT count(*) FROM calendar_change WHERE state = 'pending'"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT max(attempts) FROM calendar_change"));

        server.Intercept = null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT"));
        Assert.Equal(["LOCATION:Room 2"], Lines(Content(work, OnlyName(work)), "LOCATION"));
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_version_conflict_reads_the_new_version_back_and_applies_the_edit_to_it_once()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 另一個用戶端在這一輪的同步之後、寫入之前修改了其他欄位
        bool changed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !changed)
            {
                changed = true;
                server.Put(work, "mine.ics", Personal("mine", "Planning", location: "Room 3"));
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT"));
        string stored = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Mine"], Lines(stored, "SUMMARY"));
        Assert.Equal(["LOCATION:Room 3"], Lines(stored, "LOCATION"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_version_conflict_whose_new_version_changed_the_same_field_diverges_without_a_second_write()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        bool changed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !changed)
            {
                changed = true;
                server.Put(work, "mine.ics", Personal("mine", "Theirs"));
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(["SUMMARY:Theirs"], Lines(Content(work, "mine.ics"), "SUMMARY"));
        Assert.Equal(CalendarWriteProblemReason.Diverged, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
    }

    [Fact]
    public async Task A_rejected_edit_is_abandoned_and_the_display_returns_to_the_server_version()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(403) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteKind.Edit, CalendarWriteProblemReason.Rejected, "403"), (problem.Kind, problem.Reason, problem.ServerDetail));
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM calendar_resource WHERE local_content IS NOT NULL"));

        await fixture.Writes.DiscardAsync(problem.Change, _cancellationToken);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(1, fixture.Count("calendar_resource"));
    }

    [Fact]
    public async Task An_edit_whose_event_was_deleted_on_the_server_diverges_without_fields_and_cannot_be_overwritten()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        FakeCalDav.Delete(work, "mine.ics");
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT");
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteProblemReason.Diverged, 0), (problem.Reason, problem.DivergedFields.Count));
        Assert.Equal(0, fixture.Count("calendar_event"));

        await fixture.Editing.OverwriteAsync(problem.Change, _cancellationToken);
        Assert.Equal(problem.Change, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Change);
        await fixture.Writes.DiscardAsync(problem.Change, _cancellationToken);
        Assert.Equal(0, fixture.Count("calendar_resource"));
    }

    [Fact]
    public async Task During_the_restore_hold_events_can_be_edited_here_but_nothing_is_sent_until_it_is_released()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        var hold = new TestRestoreHold(held: true);
        await using var fixture = new CalendarFixture(server, hold);
        await fixture.Store.EnableAsync(fixture.Account, new CalendarAccountSettings(true, server.Start, null), [], _cancellationToken);
        await fixture.Store.ReconcileAsync(
            fixture.Account,
            [new ListedCalendar(server.Url(work.Path), "work", string.Empty, null, false, CalendarOwnership.Mine, [], null, CalendarCapabilities.Unknown(canWrite: true), false)],
            _cancellationToken);
        StoredCalendar calendar = Assert.Single(await fixture.Store.GetCalendarsAsync(fixture.Account, _cancellationToken));
        await fixture.Store.WriteServerResourcesAsync(
            calendar.Id,
            fixture.Account,
            [new ServerResource(server.Url(work.Path + "mine.ics"), work.Resources["mine.ics"].ETag, work.Resources["mine.ics"].Content)],
            _cancellationToken);
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Equal(CalendarSyncState.PausedAfterRestore, status.State);
        Assert.Empty(server.Server.Requests);
        Assert.Equal("Mine", fixture.Scalar<string>("SELECT summary FROM calendar_event"));

        await hold.ReleaseAsync(_cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(["SUMMARY:Mine"], Lines(Content(work, "mine.ics"), "SUMMARY"));
    }
}
