using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 要寄的邀請在送出寫入之前記錄（等待寫入），確認時改為待寄：寫入成功而確認之前中斷時，下一輪的早已套用寄出一份；
/// 從未送出寫入的早已套用（其他地方做了相同的修改）不寄，確定沒有到達伺服器的寫入（412）也不算已送出寫入；
/// 412 之後重新套用時只留下新的規劃；已分歧、被拒、放棄時不留下等待寫入的列；
/// 分割的兩步各自記錄、各自改為待寄。
/// </summary>
public sealed class CalendarInvitationRecordingTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_write_interrupted_before_it_was_confirmed_sends_its_invitations_once_when_the_next_round_finds_it_applied()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 伺服器保存了寫入，回應卻沒有回來
        server.Intercept = request =>
        {
            if (request.Method != "PUT")
            {
                return null;
            }

            server.Put(work, "mine.ics", request.Body!);
            return Replies.Status(503);
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal("awaiting_write", States(fixture));
        server.Intercept = null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Single(planner.Inputs);
        Assert.Equal("pending", States(fixture));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task An_intent_that_was_never_written_sends_nothing_when_another_client_already_made_the_same_change()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        server.Put(work, "mine.ics", Personal("mine", "Mine"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT");
        Assert.Empty(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_write_that_certainly_did_not_arrive_is_not_counted_as_written_when_a_later_round_finds_the_same_change()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 寫入回 412（另一個用戶端先做了完全相同的修改），讀回又暫時失敗：這一輪結束時，這筆意圖不算已送出寫入
        bool conflicted = false;
        bool readFailed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !conflicted)
            {
                conflicted = true;
                server.Put(work, "mine.ics", Personal("mine", "Mine"));
                return Replies.Status(412);
            }

            if (request.Method == "GET" && conflicted && !readFailed)
            {
                readFailed = true;
                return Replies.Status(503);
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.True(readFailed);
        Assert.Equal(0, fixture.Scalar<long>("SELECT written FROM calendar_change"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Single(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task After_a_version_conflict_only_the_invitations_planned_for_the_write_sent_again_remain()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);

        // 另一個用戶端在寫入之前改了另一個欄位：412，讀回之後重新套用再送一次
        bool conflicted = false;
        server.Intercept = request =>
        {
            if (request.Method != "PUT" || conflicted)
            {
                return null;
            }

            conflicted = true;
            server.Put(work, "mine.ics", Personal("mine", "Planning", location: "Room 7"));
            return Replies.Status(412);
        };

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT"));
        Assert.Equal(2, planner.Inputs.Count);
        string text = fixture.Scalar<string>("SELECT calendar_text FROM calendar_invitation");
        Assert.Equal(["LOCATION:Room 7"], Lines(text, "LOCATION"));
        Assert.Equal(["SUMMARY:Mine"], Lines(text, "SUMMARY"));
        Assert.Equal("pending", States(fixture));
    }

    [Fact]
    public async Task A_write_that_diverged_after_a_version_conflict_leaves_no_invitations_waiting()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        bool conflicted = false;
        server.Intercept = request =>
        {
            if (request.Method != "PUT" || conflicted)
            {
                return null;
            }

            conflicted = true;
            server.Put(work, "mine.ics", Personal("mine", "Theirs"));
            return Replies.Status(412);
        };

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteProblemReason.Diverged, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
        Assert.Single(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT written FROM calendar_change"));
    }

    [Fact]
    public async Task A_rejected_write_leaves_no_invitations_waiting()
    {
        (FakeCalDav server, _) = Server();
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(403) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteProblemReason.Rejected, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
        Assert.Single(planner.Inputs);
        Assert.Equal(0, fixture.Count("calendar_invitation"));
    }

    [Fact]
    public async Task Discarding_an_intent_whose_write_may_have_been_sent_leaves_no_invitations_waiting()
    {
        (FakeCalDav server, _) = Server();
        await using var fixture = new CalendarFixture(server, planner: new RecordingPlanner());
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "mine.ics"));
        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Mine" }), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(503) : null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal("awaiting_write", States(fixture));
        Assert.Equal(1, fixture.Scalar<long>("SELECT written FROM calendar_change"));

        await fixture.Writes.DiscardAsync(queued.Change!.Value, _cancellationToken);

        Assert.Equal(0, fixture.Count("calendar_invitation"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Each_step_of_a_split_records_its_own_invitations_and_both_are_sent_once()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        var planner = new RecordingPlanner();
        await using var fixture = new CalendarFixture(server, planner: planner);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        // 剩下的部分建立成功；截止原系列的寫入保存了，回應卻沒有回來
        server.Intercept = request =>
        {
            if (request.Method != "PUT" || request.Header("If-Match") is null)
            {
                return null;
            }

            server.Put(work, "weekly.ics", request.Body!);
            return Replies.Status(503);
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal("0:pending,1:awaiting_write", Steps(fixture));
        server.Intercept = null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, planner.Inputs.Count);
        Assert.Single(server.Server.Requests, request => request.Method == "PUT" && request.Header("If-Match") is not null);
        Assert.Equal("0:pending,1:pending", Steps(fixture));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    private static (FakeCalDav Server, FakeCalendar Work) Server()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "mine.ics", Personal("mine", "Planning"));
        return (server, work);
    }

    private static string States(CalendarFixture fixture) =>
        string.Join(',', fixture.Storage.Connection.Query<string>("SELECT state FROM calendar_invitation ORDER BY id"));

    private static string Steps(CalendarFixture fixture) =>
        string.Join(',', fixture.Storage.Connection.Query<string>("SELECT step || ':' || state FROM calendar_invitation ORDER BY step, id"));
}
