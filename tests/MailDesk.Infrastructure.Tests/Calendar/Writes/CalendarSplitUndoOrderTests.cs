using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditRequests;
using static MailDesk.Infrastructure.Tests.Calendar.Writes.CalendarEditTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 分割的復原與重做是一筆兩步的意圖：建設性的一步（復原時恢復原系列、重做時建立剩下的部分）確認之後才送出破壞性的一步
/// （刪除剩下的部分、截止原系列）。建設性的一步被拒或已分歧時破壞性的一步不送出；以我的修改覆寫已分歧的一步時只覆寫那一步，
/// 另一步照常比較；中斷之後重新啟動時從確認的那一步接著做，只送出一次。
/// </summary>
public sealed class CalendarSplitUndoOrderTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task When_restoring_the_series_is_rejected_the_remainder_is_not_deleted()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(entry, _cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;
            server.Intercept = request => request.Method == "PUT" ? Replies.Status(403) : null;

            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

            Assert.DoesNotContain(server.Server.Requests.Skip(before), request => request.Method == "DELETE");
            Assert.Equal(2, work.Resources.Count);
            CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal((CalendarWriteKind.Restore, CalendarWriteProblemReason.Rejected), (problem.Kind, problem.Reason));

            // 本機回到伺服器的版本：剩下的部分仍然顯示
            Assert.True(fixture.Scalar<long>("SELECT count(*) FROM calendar_event WHERE summary = 'Standup (new)'") > 0);
        }
    }

    [Fact]
    public async Task When_the_series_changed_elsewhere_undoing_the_split_writes_nothing()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(entry, _cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;

            // 送出之前另一個用戶端改了截止之後的原系列：恢復原系列已分歧，剩下的部分也不刪除
            server.Put(work, "weekly.ics", Content(work, "weekly.ics").Replace("SUMMARY:Standup", "SUMMARY:Standup (theirs)", StringComparison.Ordinal));
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

            Assert.DoesNotContain(server.Server.Requests.Skip(before), request => request.Method is "PUT" or "DELETE");
            Assert.Equal(2, work.Resources.Count);
            CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal((CalendarWriteKind.Restore, CalendarWriteProblemReason.Diverged), (problem.Kind, problem.Reason));
        }
    }

    [Fact]
    public async Task Overwriting_a_diverged_undo_of_a_split_forces_only_the_series_and_still_compares_the_remainder()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            string remainder = work.Resources.Keys.Single(name => name != "weekly.ics");
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(entry, _cancellationToken))?.Outcome);

            // 另一個用戶端兩個都改了：原系列已分歧，以我的修改覆寫；剩下的部分仍然要比較，不會沒看到就刪除
            server.Put(work, "weekly.ics", Content(work, "weekly.ics").Replace("SUMMARY:Standup", "SUMMARY:Standup (theirs)", StringComparison.Ordinal));
            server.Put(work, remainder, Content(work, remainder).Replace("SUMMARY:Standup (new)", "SUMMARY:Standup (theirs, new)", StringComparison.Ordinal));
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            CalendarWriteProblem diverged = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal(CalendarWriteProblemReason.Diverged, diverged.Reason);
            int before = server.Server.Requests.Count;

            await fixture.Editing.OverwriteAsync(diverged.Change, _cancellationToken);
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

            Assert.Equal(["PUT weekly.ics"], server.Server.Requests.Skip(before).Where(request => request.Method is "PUT" or "DELETE").Select(request => request.Method + " " + request.Uri.Segments[^1]));
            Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
            Assert.Equal(["SUMMARY:Standup (theirs, new)"], Lines(Content(work, remainder), "SUMMARY"));
            CalendarWriteProblem again = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal((diverged.Change, CalendarWriteProblemReason.Diverged), (again.Change, again.Reason));
        }
    }

    [Fact]
    public async Task Undoing_a_split_interrupted_after_the_series_was_restored_deletes_the_remainder_once_after_a_restart()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            string remainder = work.Resources.Keys.Single(name => name != "weekly.ics");
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.UndoAsync(entry, _cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;

            // 恢復原系列的寫入保存了，回應卻沒有回來；接著程式結束
            server.Intercept = request =>
            {
                if (request.Method != "PUT")
                {
                    return null;
                }

                server.Put(work, "weekly.ics", request.Body!);
                return Replies.Status(503);
            };
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.DoesNotContain(server.Server.Requests.Skip(before), request => request.Method == "DELETE");
            Assert.Equal(2, work.Resources.Count);
            server.Intercept = null;

            await using (CalendarSyncService restarted = fixture.Restart())
            {
                await restarted.RunOnceAsync(fixture.Account, _cancellationToken);
            }

            List<FakeRequest> writes = [.. server.Server.Requests.Skip(before).Where(request => request.Method is "PUT" or "DELETE")];
            Assert.Equal(["PUT weekly.ics", "DELETE " + remainder], writes.Select(request => request.Method + " " + request.Uri.Segments[^1]));
            Assert.Equal(["weekly.ics"], work.Resources.Keys);
            Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
            Assert.Equal(0, fixture.Count("calendar_change"));
        }
    }

    [Fact]
    public async Task When_creating_the_remainder_again_is_rejected_redo_does_not_truncate_the_series()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            await fixture.Editing.UndoAsync(entry, _cancellationToken);
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.Equal(["weekly.ics"], work.Resources.Keys);
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.RedoAsync(_cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;
            server.Intercept = request => request.Method == "PUT" && request.Header("If-None-Match") == "*" ? Replies.Status(403) : null;

            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

            Assert.DoesNotContain(server.Server.Requests.Skip(before), request => request.Method == "PUT" && request.Header("If-Match") is not null);
            Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
            CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal((CalendarWriteKind.Restore, CalendarWriteProblemReason.Rejected), (problem.Kind, problem.Reason));
        }
    }

    [Fact]
    public async Task When_another_event_took_the_remainders_address_redo_does_not_truncate_the_series()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            string remainder = work.Resources.Keys.Single(name => name != "weekly.ics");
            await fixture.Editing.UndoAsync(entry, _cancellationToken);
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.Equal(["weekly.ics"], work.Resources.Keys);
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.RedoAsync(_cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;

            // 送出之前另一個用戶端在剩下的部分原來的網址放了另一個事件：重新建立已分歧，原系列也不截止
            server.Put(work, remainder, Personal("other", "Other event"));
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

            Assert.DoesNotContain(server.Server.Requests.Skip(before), request => request.Method == "DELETE" || (request.Method == "PUT" && request.Header("If-Match") is not null));
            Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
            Assert.Equal(["SUMMARY:Other event"], Lines(Content(work, remainder), "SUMMARY"));
            CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
            Assert.Equal((CalendarWriteKind.Restore, CalendarWriteProblemReason.Diverged), (problem.Kind, problem.Reason));
        }
    }

    [Fact]
    public async Task Redoing_a_split_interrupted_after_the_remainder_was_created_truncates_the_series_once_after_a_restart()
    {
        (FakeCalDav server, FakeCalendar work, CalendarFixture fixture, long entry) = await SplitAsync();
        await using (fixture)
        {
            await fixture.Editing.UndoAsync(entry, _cancellationToken);
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.Equal(CalendarEditOutcome.Queued, (await fixture.Editing.RedoAsync(_cancellationToken))?.Outcome);
            int before = server.Server.Requests.Count;

            // 重新建立剩下的部分保存了，回應卻沒有回來；接著程式結束
            server.Intercept = request =>
            {
                if (request.Method != "PUT" || request.Header("If-None-Match") != "*")
                {
                    return null;
                }

                server.Put(work, request.Uri.Segments[^1], request.Body!);
                return Replies.Status(503);
            };
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], Lines(Content(work, "weekly.ics"), "RRULE"));
            server.Intercept = null;

            await using (CalendarSyncService restarted = fixture.Restart())
            {
                await restarted.RunOnceAsync(fixture.Account, _cancellationToken);
            }

            Assert.Single(server.Server.Requests.Skip(before), request => request.Method == "PUT" && request.Header("If-None-Match") == "*");
            Assert.Single(server.Server.Requests.Skip(before), request => request.Method == "PUT" && request.Header("If-Match") is not null);
            Assert.Equal(2, work.Resources.Count);
            Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], Lines(Content(work, "weekly.ics"), "RRULE"));
            Assert.Equal(0, fixture.Count("calendar_change"));
        }
    }

    /// <summary>每週的系列在 12-21 分割並送出；傳回復原的項目。</summary>
    private async Task<(FakeCalDav Server, FakeCalendar Work, CalendarFixture Fixture, long Entry)> SplitAsync()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "weekly.ics", Weekly("weekly", "Standup"));
        var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        EditableCalendarEvent target = await LoadAsync(fixture, Resource(fixture, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        CalendarEventEditResult split = await fixture.Editing.UpdateAsync(
            Update(target, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(2, work.Resources.Count);
        return (server, work, fixture, split.UndoEntry!.Value);
    }
}
