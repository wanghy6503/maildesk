using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 復原與重做：以快照寫回（建立的復原是刪除、刪除的復原以原來的網址重新建立），序號是伺服器目前的值加一；伺服器的內容已在其他地方修改時不覆寫；
/// 還沒有送出就復原時伺服器最後與本機一致；伺服器改寫了寫入的內容時快照跟著更新；分割的復原恢復原系列並刪除剩下的部分；
/// 堆疊最多 50 個項目，新的動作清空重做，以項目指定的復原不在堆疊中時沒有結果。
/// </summary>
public sealed class CalendarUndoTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Undoing_a_create_deletes_the_event_and_redoing_creates_it_again_at_the_same_address()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Editing.GetWritableCalendarsAsync(_cancellationToken));
        CalendarEventEditResult created = await fixture.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        string name = OnlyName(work);

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(created.UndoEntry, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, undone?.Outcome);
        Assert.Equal(0, fixture.Count("calendar_event"));
        Assert.False(fixture.Editing.CanUndo);
        Assert.True(fixture.Editing.CanRedo);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Empty(work.Resources);
        Assert.Single(server.Server.Requests, request => request.Method == "DELETE");

        CalendarEventEditResult? redone = await fixture.Editing.RedoAsync(_cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, redone?.Outcome);
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(name, OnlyName(work));
        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT" && request.Header("If-None-Match") == "*"));
        Assert.True(fixture.Editing.CanUndo);
        Assert.False(fixture.Editing.CanRedo);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Undoing_an_edit_writes_the_earlier_content_with_the_server_sequence_plus_one()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult edited = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(1, Sequence(Content(work, "mine.ics")));

        await fixture.Editing.UndoAsync(edited.UndoEntry, _cancellationToken);
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        string undone = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Planning"], Lines(undone, "SUMMARY"));
        Assert.Equal(2, Sequence(undone));
        Assert.Equal(["X-OTHER-CLIENT;KEEP=yes:keep me"], Lines(undone, "X-OTHER-CLIENT"));

        await fixture.Editing.RedoAsync(_cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        string redone = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Mine"], Lines(redone, "SUMMARY"));
        Assert.Equal(3, Sequence(redone));
    }

    [Fact]
    public async Task Undo_does_not_overwrite_a_change_made_elsewhere()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult edited = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        server.Put(work, "mine.ics", Personal("mine", "Mine", location: "Room 7"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        int puts = server.Server.Requests.Count(request => request.Method == "PUT");

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(edited.UndoEntry, _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.EventNotFound, undone?.Outcome);
        Assert.False(fixture.Editing.CanUndo);
        Assert.False(fixture.Editing.CanRedo);
        Assert.Equal(puts, server.Server.Requests.Count(request => request.Method == "PUT"));
        Assert.Equal(["LOCATION:Room 7"], Lines(Content(work, "mine.ics"), "LOCATION"));
    }

    [Fact]
    public async Task Undoing_a_delete_creates_the_event_again_at_its_original_address()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult deleted = await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Empty(work.Resources);
        Assert.Equal(0, fixture.Count("calendar_resource"));

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(deleted.UndoEntry, _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, undone?.Outcome);
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        string recreated = Content(work, "mine.ics");
        Assert.Equal(["SUMMARY:Planning"], Lines(recreated, "SUMMARY"));
        Assert.Equal(1, Sequence(recreated));
        Assert.Equal("*", server.Server.Requests.Last(request => request.Method == "PUT").Header("If-None-Match"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Undoing_before_anything_was_sent_leaves_the_server_matching_this_computer()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.DeleteAsync(Delete(target), _cancellationToken);

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(null, _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, undone?.Outcome);
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(["delete", "restore"], fixture.Storage.Connection.Query<string>("SELECT kind FROM calendar_change ORDER BY id"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(["SUMMARY:Planning"], Lines(Content(work, "mine.ics"), "SUMMARY"));
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(Content(work, "mine.ics"), fixture.Scalar<string>("SELECT content FROM calendar_resource"));
        Assert.Equal("Planning", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
    }

    [Fact]
    public async Task An_edit_the_server_rewrote_when_it_was_written_can_still_be_undone()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult edited = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 伺服器保存時加入自己的屬性，回應沒有可用的版本：確認的內容以讀回的為準，復原的快照也跟著更新
        bool rewritten = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !rewritten)
            {
                rewritten = true;
                server.Put(work, "mine.ics", request.Body!.Replace("END:VEVENT", "X-SERVER-ADDED:1\r\nEND:VEVENT", StringComparison.Ordinal));
                return Replies.Status(204);
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Single(Lines(fixture.Scalar<string>("SELECT content FROM calendar_resource"), "X-SERVER-ADDED"));

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(edited.UndoEntry, _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, undone?.Outcome);
        Assert.Equal(["SUMMARY:Planning"], Lines(Content(work, "mine.ics"), "SUMMARY"));
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }

    [Fact]
    public async Task Undoing_a_split_restores_the_series_and_removes_the_remainder()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        CalendarEventEditResult split = await fixture.Editing.UpdateAsync(
            Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(2, work.Resources.Count);

        CalendarEventEditResult? undone = await fixture.Editing.UndoAsync(split.UndoEntry, _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, undone?.Outcome);
        Assert.Equal(["weekly.ics"], work.Resources.Keys);
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
        Assert.Equal(1, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));

        await fixture.Editing.RedoAsync(_cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(2, work.Resources.Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], Lines(Content(work, "weekly.ics"), "RRULE"));
    }

    [Fact]
    public async Task The_stack_keeps_fifty_entries_and_a_new_action_clears_redo()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        var changes = 0;
        fixture.Editing.Changed += (_, _) => changes++;
        var entries = new List<long>();
        for (int round = 0; round < CalendarEditingService.UndoLimit + 1; round++)
        {
            EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
            CalendarEventEditResult edited = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Round " + round }), _cancellationToken);
            entries.Add(edited.UndoEntry!.Value);
        }

        Assert.True(changes >= CalendarEditingService.UndoLimit + 1);
        Assert.Null(await fixture.Editing.UndoAsync(entries[0], _cancellationToken));
        Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(null, _cancellationToken))?.Outcome);
        Assert.True(fixture.Editing.CanRedo);

        EditableCalendarEvent latest = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(latest, fields => fields with { Location = "Room 5" }), _cancellationToken);
        Assert.False(fixture.Editing.CanRedo);
        Assert.Null(await fixture.Editing.RedoAsync(_cancellationToken));
    }
}
