using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 移除被取消的事件（來賓的副本）：某一次時加上排除、整個事件時刪除我的副本；不改序號與時間戳記、不呼叫邀請的規劃者；
/// 經過意圖、投影與送出，可以復原。我是主辦人時不允許；那一次已經不在時沒有改變。
/// </summary>
public sealed class CalendarCancellationTests
{
    private static readonly CalendarTime Cancelled = At("2026-12-14T09:00:00Z");

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Removing_a_cancelled_occurrence_excludes_it_without_touching_the_sequence_or_stamp_and_can_be_undone()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "series.ics", CalendarTesting.Weekly("series", "Review"));
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        CalendarResourceId resource = Resource(fixture, "series.ics");
        string before = Content(work, "series.ics");

        CalendarEventEditResult removed = await fixture.Editing.RemoveCancelledAsync(resource, Cancelled, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, removed.Outcome);
        Assert.NotNull(removed.UndoEntry);
        Assert.Null(await fixture.Editing.LoadAsync(resource, Cancelled, _cancellationToken));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        string stored = Content(work, "series.ics");
        Assert.Contains("20261214T090000Z", Assert.Single(Lines(stored, "EXDATE")), StringComparison.Ordinal);
        Assert.Equal(Lines(before, "DTSTAMP"), Lines(stored, "DTSTAMP"));
        Assert.Equal(Lines(before, "SEQUENCE"), Lines(stored, "SEQUENCE"));
        Assert.Empty(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_change"));

        Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(removed.UndoEntry, _cancellationToken))?.Outcome);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Empty(Lines(Content(work, "series.ics"), "EXDATE"));
        Assert.NotNull(await fixture.Editing.LoadAsync(resource, Cancelled, _cancellationToken));
    }

    [Fact]
    public async Task Removing_a_cancelled_event_deletes_my_copy_and_undoing_creates_it_again()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "invite.ics", CalendarTesting.Event("invite", "Review"));
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        CalendarResourceId resource = Resource(fixture, "invite.ics");

        CalendarEventEditResult removed = await fixture.Editing.RemoveCancelledAsync(resource, null, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, removed.Outcome);
        Assert.Equal(0, fixture.Count("calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Single(server.Server.Requests, request => request.Method == "DELETE");
        Assert.Empty(work.Resources);
        Assert.Empty(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_resource"));

        Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(removed.UndoEntry, _cancellationToken))?.Outcome);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(["SUMMARY:Review"], Lines(Content(work, "invite.ics"), "SUMMARY"));
        Assert.Equal("Review", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
    }

    [Fact]
    public async Task A_removal_whose_copy_disappeared_from_the_server_completes_without_writing()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "invite.ics", CalendarTesting.Event("invite", "Review"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        await fixture.Editing.RemoveCancelledAsync(Resource(fixture, "invite.ics"), null, _cancellationToken);
        FakeCalDav.Delete(work, "invite.ics");

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method is "PUT" or "DELETE");
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(0, fixture.Count("calendar_resource"));
    }

    [Fact]
    public async Task The_organizer_cannot_remove_an_event_as_cancelled()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        CalendarEventEditResult removed = await fixture.Editing.RemoveCancelledAsync(Resource(fixture, "mine.ics"), null, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.NotAllowed, removed.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Null(removed.UndoEntry);
    }

    [Fact]
    public async Task Removing_an_occurrence_that_is_already_gone_changes_nothing()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "series.ics", CalendarTesting.Weekly("series", "Review"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarResourceId resource = Resource(fixture, "series.ics");
        await fixture.Editing.RemoveCancelledAsync(resource, Cancelled, _cancellationToken);

        CalendarEventEditResult again = await fixture.Editing.RemoveCancelledAsync(resource, Cancelled, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.NoChange, again.Outcome);
        Assert.Equal(1, fixture.Count("calendar_change"));
    }
}
