using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 分割（這一次及之後）的步驟：先以 <c>If-None-Match: *</c> 建立剩下的部分，成功後記錄步驟，再以 <c>If-Match</c> 截止原系列；
/// 第一步失敗時不截止、放棄時剩下的部分刪除；兩步之間中斷之後只做第二步；剩下的部分已經建立而步驟沒有記下時認得它、不建立第二份；
/// 已分歧時兩步都不做；目標是第一次時當成所有的發生。
/// </summary>
public sealed class CalendarSplitSendTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_split_creates_the_remainder_before_truncating_the_original()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));

        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(
            Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Equal(target.Resource, queued.Resource);
        Assert.Equal(2, fixture.Count("calendar_resource"));
        Assert.Equal("split|0", fixture.Scalar<string>("SELECT kind || '|' || step FROM calendar_change WHERE related_resource_id IS NOT NULL"));
        Assert.Equal(["Standup", "Standup (new)"], fixture.Storage.Connection.Query<string>("SELECT summary FROM calendar_event ORDER BY summary"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest[] puts = [.. server.Server.Requests.Where(request => request.Method == "PUT")];
        Assert.Equal(2, puts.Length);
        Assert.Equal("*", puts[0].Header("If-None-Match"));
        Assert.NotNull(puts[1].Header("If-Match"));
        Assert.EndsWith("/weekly.ics", puts[1].Uri.AbsolutePath, StringComparison.Ordinal);
        string original = Content(work, "weekly.ics");
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], Lines(original, "RRULE"));
        string remainder = Content(work, Assert.Single(work.Resources.Keys, name => name != "weekly.ics"));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=2"], Lines(remainder, "RRULE"));
        Assert.Equal(["DTSTART:20261221T090000Z"], Lines(remainder, "DTSTART"));
        Assert.Equal(["SUMMARY:Standup (new)"], Lines(remainder, "SUMMARY"));
        Assert.DoesNotContain("UID:weekly", remainder, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task When_creating_the_remainder_is_rejected_the_original_is_not_truncated_and_discarding_removes_the_remainder()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" && request.Header("If-None-Match") == "*" ? Replies.Status(403) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT" && request.Header("If-Match") is not null);
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteKind.Split, CalendarWriteProblemReason.Rejected), (problem.Kind, problem.Reason));
        Assert.Equal(["Standup"], fixture.Storage.Connection.Query<string>("SELECT DISTINCT summary FROM calendar_event"));

        await fixture.Writes.DiscardAsync(problem.Change, _cancellationToken);
        Assert.Equal(1, fixture.Count("calendar_resource"));
        Assert.Single(work.Resources);
    }

    [Fact]
    public async Task After_a_stop_between_the_steps_the_next_round_only_truncates_the_original()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" && request.Header("If-Match") is not null ? Replies.Status(503) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, work.Resources.Count);
        Assert.Equal(1, fixture.Scalar<long>("SELECT step FROM calendar_change"));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));

        server.Intercept = null;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT" && request.Header("If-None-Match") == "*");
        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT" && request.Header("If-Match") is not null));
        Assert.Equal(2, work.Resources.Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], Lines(Content(work, "weekly.ics"), "RRULE"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_remainder_created_before_a_crash_that_lost_the_step_is_recognized_and_not_created_twice()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        // 伺服器建立了剩下的部分，回應卻沒有到達：步驟沒有記下
        bool created = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && request.Header("If-None-Match") == "*" && !created)
            {
                created = true;
                server.Put(work, request.Uri.Segments[^1], request.Body!);
                return Replies.Status(503);
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(0, fixture.Scalar<long>("SELECT step FROM calendar_change"));

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Single(server.Server.Requests, request => request.Method == "PUT" && request.Header("If-None-Match") == "*");
        Assert.Equal(2, work.Resources.Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], Lines(Content(work, "weekly.ics"), "RRULE"));
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(2, fixture.Count("calendar_resource"));
    }

    [Fact]
    public async Task A_split_whose_series_was_changed_elsewhere_does_neither_step()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        await fixture.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);

        server.Put(work, "weekly.ics", Weekly("weekly", "Daily sync"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT");
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteKind.Split, CalendarWriteProblemReason.Diverged), (problem.Kind, problem.Reason));
        Assert.Equal([CalendarEditableField.Summary], problem.DivergedFields);
        Assert.Equal(["Daily sync"], fixture.Storage.Connection.Query<string>("SELECT DISTINCT summary FROM calendar_event"));
    }

    [Fact]
    public async Task This_and_following_at_the_first_occurrence_changes_all_occurrences()
    {
        (FakeCalDav server, FakeCalendar work) = Server();
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-07T09:00:00Z"));

        CalendarEventEditResult queued = await fixture.Editing.UpdateAsync(
            Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.False(target.CanSplit);
        Assert.Equal(CalendarEditOutcome.Queued, queued.Outcome);
        Assert.Single(work.Resources);
        Assert.Equal(["SUMMARY:Standup (new)"], Lines(Content(work, "weekly.ics"), "SUMMARY"));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
    }

    private static (FakeCalDav Server, FakeCalendar Work) Server()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        return (server, work);
    }
}
