using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 刪除的投影與送出：待送出的刪除讓事件在本機立即不顯示，同步取回的新版本不讓它重新出現；以 <c>If-Match</c> 刪除資源、404 視為成功；
/// 只刪除一次發生時寫入排除；刪除已分歧時恢復顯示伺服器的版本；伺服器上已經沒有它時刪除直接完成。
/// </summary>
public sealed class CalendarDeleteSendTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deleted_event_is_gone_here_at_once_and_a_new_server_version_does_not_bring_it_back()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));

        CalendarEventEditResult queued = await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Equal(0, fixture.Count("calendar_event"));
        Assert.Equal(1, fixture.Scalar<long>("SELECT local_deleted FROM calendar_resource"));
        Assert.Null(await fixture.Editing.LoadAsync(target.Resource, null, _cancellationToken));

        // 另一個用戶端只改了這個用戶端不比較的內容（未知的屬性）：新的版本，刪除仍然適用
        string newer = server.Put(work, "mine.ics", Personal("mine", "Planning").Replace("keep me", "kept by them", StringComparison.Ordinal));
        server.Intercept = request => request.Method == "DELETE" ? Replies.Status(503) : null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(0, fixture.Count("calendar_event"));

        server.Intercept = null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest[] deletes = [.. server.Server.Requests.Where(request => request.Method == "DELETE")];
        Assert.Equal(2, deletes.Length);
        Assert.All(deletes, delete => Assert.Equal(newer, delete.Header("If-Match")));
        Assert.Empty(work.Resources);
        Assert.Equal(0, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Deleting_an_event_that_is_already_gone_on_the_server_counts_as_done()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);

        // 送出時伺服器回 404（列出時還在，刪除時已經不在）
        server.Intercept = request => request.Method == "DELETE" ? Replies.Status(404) : null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_pending_delete_of_an_event_that_vanished_from_the_server_completes_without_a_request()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);

        FakeCalDav.Delete(work, "mine.ics");
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "DELETE");
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task An_event_created_and_deleted_before_anything_was_sent_is_created_and_then_deleted_in_order()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        CalendarEventEditResult created = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        EditableCalendarEvent target = await LoadAsync(fixture, created.Resource!.Value);

        CalendarEventEditResult deleted = await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, deleted.Outcome);
        Assert.Equal(0, fixture.Count("calendar_event"));
        Assert.Equal("||1", fixture.Scalar<string>("SELECT ifnull(etag, '') || '|' || ifnull(local_content, '') || '|' || local_deleted FROM calendar_resource"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(["PUT", "DELETE"], server.Server.Requests.Where(request => request.Method is "PUT" or "DELETE").Select(request => request.Method));
        Assert.Empty(work.Resources);
        Assert.Equal(0, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Deleting_one_occurrence_writes_an_exclusion_and_keeps_the_series()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-14T09:00:00Z"));

        CalendarEventEditResult queued = await fixture.Editing.DeleteAsync(Delete(target, CalendarEditScope.ThisOccurrence), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.NotNull(put.Header("If-Match"));
        string stored = Content(work, "weekly.ics");
        Assert.Equal(["EXDATE:20261214T090000Z"], Lines(stored, "EXDATE"));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(stored, "RRULE"));
        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "DELETE");
    }

    [Fact]
    public async Task A_delete_whose_event_was_changed_elsewhere_diverges_and_the_event_shows_again()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);

        server.Put(work, "mine.ics", Personal("mine", "Planning (moved)"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "DELETE");
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteKind.Delete, CalendarWriteProblemReason.Diverged), (problem.Kind, problem.Reason));
        Assert.Equal([CalendarEditableField.Summary], problem.DivergedFields);
        Assert.Equal("Planning (moved)", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT local_deleted FROM calendar_resource"));

        // 以我的修改覆寫：不再比較看到的值，刪除
        await fixture.Editing.OverwriteAsync(problem.Change, _cancellationToken);
        Assert.Equal(0, fixture.Count("calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Empty(work.Resources);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }
}
