using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 以我的修改覆寫已分歧的修改（改變的欄位寫成改成的值，其他欄位保留伺服器的值）；要寄的邀請在送出寫入之前記錄、確認時改為待寄：
/// 每次寫入呼叫規劃者一次、分割呼叫兩次（剩下的部分與截止的原系列）、規劃者擲出例外時寫入照樣送出與確認；
/// 關閉同步時刪除要寄的邀請；伺服器上消失的資源在刪除之後復原時重新建立。
/// </summary>
public sealed class CalendarOverwriteAndInvitationTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overwriting_a_diverged_edit_writes_my_changed_fields_and_keeps_the_rest_of_the_server_version()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        server.Put(work, "mine.ics", Personal("mine", "Theirs", location: "Room 7"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(CalendarWriteProblemReason.Diverged, problem.Reason);

        await fixture.Editing.OverwriteAsync(problem.Change, _cancellationToken);

        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal("Mine", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        string stored = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Mine"], Lines(stored, "SUMMARY"));
        Assert.Equal(["LOCATION:Room 7"], Lines(stored, "LOCATION"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Overwriting_does_nothing_for_intents_that_are_not_diverged()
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

        await fixture.Editing.OverwriteAsync(problem.Change, _cancellationToken);
        await fixture.Editing.OverwriteAsync(new CalendarChangeId(999), _cancellationToken);

        Assert.Equal(CalendarWriteProblemReason.Rejected, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
    }

    [Fact]
    public async Task Each_confirmed_write_records_the_planned_invitations_in_the_same_step()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        CalendarEventEditResult created = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        EditableCalendarEvent target = await LoadAsync(fixture, created.Resource!.Value);
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Location = "Room 2" }), _cancellationToken);
        await fixture.Editing.DeleteAsync(Delete(target with { Fields = target.Fields with { Location = "Room 2" } }), _cancellationToken);

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(
            [CalendarWriteKind.Create, CalendarWriteKind.Edit, CalendarWriteKind.Delete],
            planner.Inputs.Select(input => input.Kind));
        CalendarInvitationInput create = planner.Inputs[0];
        Assert.Equal((fixture.Account, calendar.Id, (string?)null), (create.Account, create.Calendar, create.Before));
        Assert.NotNull(create.After);
        Assert.Contains(CalendarTesting.Me, create.MyAddresses);
        Assert.Equal([CalendarFieldKind.Location], planner.Inputs[1].ChangedFields);
        Assert.Null(planner.Inputs[2].After);
        Assert.Equal(
            ["request|pending|[\"guest@example.org\"]", "request|pending|[\"guest@example.org\"]", "cancel|pending|[\"guest@example.org\"]"],
            fixture.Storage.Connection.Query<string>("SELECT method || '|' || state || '|' || recipients FROM calendar_invitation ORDER BY id"));
    }

    [Fact]
    public async Task A_split_plans_the_remainder_and_then_the_truncated_series()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, planner.Inputs.Count);
        Assert.All(planner.Inputs, input => Assert.Equal((CalendarWriteKind.Split, CalendarEditScope.ThisAndFollowing), (input.Kind, input.Scope)));
        Assert.Null(planner.Inputs[0].Before);
        Assert.NotEqual("weekly", planner.Inputs[0].Uid);
        Assert.Equal("weekly", planner.Inputs[1].Uid);
        Assert.NotNull(planner.Inputs[1].Before);
        Assert.Equal(2, fixture.Count("calendar_invitation"));
    }

    [Fact]
    public async Task A_planner_that_throws_does_not_stop_the_write_from_being_confirmed()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server, planner: new ThrowingPlanner());
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);

        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Single(work.Resources);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(0, fixture.Count("calendar_invitation"));
    }

    [Fact]
    public async Task Turning_calendar_sync_off_deletes_the_intents_and_the_invitations_still_to_be_sent()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server, planner: new RecordingPlanner());
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Lunch")), _cancellationToken);
        Assert.Equal(1, fixture.Count("calendar_invitation"));
        Assert.Equal(1, fixture.Count("calendar_change"));

        await fixture.Sync.DisableAsync(fixture.Account, _cancellationToken);

        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Undoing_a_delete_of_an_event_that_vanished_from_the_server_creates_it_again()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult deleted = await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);
        await fixture.Editing.UndoAsync(deleted.UndoEntry, _cancellationToken);

        // 送出之前另一個用戶端已經刪除了它：刪除直接完成，復原以原來的網址重新建立
        FakeCalDav.Delete(work, "mine.ics");
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "DELETE");
        Assert.Equal(["SUMMARY:Planning"], Lines(Content(work, "mine.ics"), "SUMMARY"));
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
    }

    private sealed class ThrowingPlanner : ICalendarInvitationPlanner
    {
        public IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input) => throw new InvalidOperationException("The planner failed.");
    }
}
