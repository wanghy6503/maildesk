using System.Text.RegularExpressions;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Restore;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// 寫入的意圖對假伺服器：加入行事曆（亂數的資源名稱、<c>If-None-Match: *</c>）、寫回回覆狀態（<c>If-Match</c>、只寫自己可寫入的副本）、
/// 衝突時讀回並重新套用、連續衝突、副本已刪除、被拒絕、行事曆改為唯讀、內容無法安全地修改，以及還原後的暫停。
/// </summary>
public sealed partial class CalendarWriteTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Adding_an_invitation_creates_a_randomly_named_resource_that_is_sent_with_if_none_match()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken));

        CalendarWriteResult queued = await fixture.Writes.AddToCalendarAsync(
            new CalendarAddRequest(fixture.Account, calendar.Id, CalendarTesting.Event("kickoff-uid", "Kickoff", "REQUEST"), InviteAnswer.Accepted, new MessageId(42)),
            _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        Assert.True(await fixture.Writes.HasUnsyncedChangesAsync(queued.Resource!.Value, _cancellationToken));
        string href = fixture.Scalar<string>("SELECT href FROM calendar_resource WHERE id = @Id", new { Id = queued.Resource.Value.Value });
        string name = href[(href.LastIndexOf('/') + 1)..];
        Assert.Matches(ResourceName(), name);
        Assert.DoesNotContain("kickoff", name, StringComparison.Ordinal);
        Assert.Equal("accepted", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));
        CalendarResourceSnapshot pending = Assert.Single(await fixture.Store.GetOverlappingAsync(Window, [calendar.Id], _cancellationToken));
        Assert.True(pending.HasUnsyncedChange);

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal("*", put.Header("If-None-Match"));
        Assert.Null(put.Header("If-Match"));
        Assert.Equal(work.Path + name, put.Uri.AbsolutePath);
        string stored = work.Resources[name].Content;
        Assert.DoesNotContain("METHOD:", stored, StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=ACCEPTED", MyAttendee(stored), StringComparison.Ordinal);
        Assert.DoesNotContain("RSVP", MyAttendee(stored), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal(work.Resources[name].ETag, fixture.Scalar<string>("SELECT etag FROM calendar_resource"));
        Assert.False(await fixture.Writes.HasUnsyncedChangesAsync(queued.Resource.Value, _cancellationToken));
        CalendarResourceSnapshot synced = Assert.Single(await fixture.Store.GetOverlappingAsync(Window, [calendar.Id], _cancellationToken));
        Assert.NotEqual(pending.ETag, synced.ETag);
    }

    [Fact]
    public async Task Adding_to_a_calendar_that_turns_out_to_have_the_event_writes_the_answer_to_that_copy_instead()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken));
        await fixture.Writes.AddToCalendarAsync(
            new CalendarAddRequest(fixture.Account, calendar.Id, CalendarTesting.Event("kickoff-uid", "Kickoff", "REQUEST"), InviteAnswer.Tentative, null),
            _cancellationToken);

        // 另一個用戶端（或伺服器自己）在送出之前已經把同一個邀請放進行事曆
        server.Put(work, "server-copy.ics", CalendarTesting.Event("kickoff-uid", "Kickoff"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.EndsWith("/server-copy.ics", put.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.NotNull(put.Header("If-Match"));
        Assert.Single(work.Resources);
        Assert.Contains("PARTSTAT=TENTATIVE", MyAttendee(work.Resources["server-copy.ics"].Content), StringComparison.Ordinal);
        Assert.Equal(1, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task The_answer_is_written_with_if_match_to_my_first_writable_copy_only()
    {
        var server = new FakeCalDav();
        FakeCalendar theirs = server.AddCalendar("theirs");
        theirs.Owner = "/u/someone/";
        FakeCalendar locked = server.AddCalendar("locked");
        locked.ReadOnly = true;
        FakeCalendar work = server.AddCalendar("work");
        foreach (FakeCalendar calendar in new[] { theirs, locked, work })
        {
            server.Put(calendar, "copy.ics", CalendarTesting.Event("weekly-sync", "Sync"));
        }

        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        string etag = work.Resources["copy.ics"].ETag;
        string invitation = CalendarTesting.Event("weekly-sync", "Sync", "REQUEST");

        CalendarCopy? copy = await fixture.Writes.FindMyCopyAsync(fixture.Account, invitation, _cancellationToken);
        CalendarWriteResult queued = await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, invitation, InviteAnswer.Declined, null), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal("work", copy?.CalendarName);
        Assert.False(copy?.IsOutdated);
        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        FakeRequest put = Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(work.Path + "copy.ics", put.Uri.AbsolutePath);
        Assert.Equal(etag, put.Header("If-Match"));
        Assert.Contains("PARTSTAT=DECLINED", MyAttendee(work.Resources["copy.ics"].Content), StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=NEEDS-ACTION", MyAttendee(theirs.Resources["copy.ics"].Content), StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=NEEDS-ACTION", MyAttendee(locked.Resources["copy.ics"].Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copies_that_are_not_mine_or_are_read_only_are_never_written()
    {
        var server = new FakeCalDav();
        FakeCalendar locked = server.AddCalendar("locked");
        locked.ReadOnly = true;
        FakeCalendar shared = server.AddCalendar("shared");
        shared.SharedIn = true;
        server.Put(locked, "a.ics", CalendarTesting.Event("only-read-only", "A"));
        server.Put(shared, "b.ics", CalendarTesting.Event("only-shared", "B"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        CalendarWriteResult readOnly = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("only-read-only", "A", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        CalendarWriteResult unknownOwner = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("only-shared", "B", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        CalendarWriteResult add = await fixture.Writes.AddToCalendarAsync(
            new CalendarAddRequest(fixture.Account, Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken), c => c.Name == "locked").Id, CalendarTesting.Event("new", "C", "REQUEST"), InviteAnswer.Accepted, null),
            _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.CalendarNotWritable, readOnly.Outcome);
        Assert.Equal(CalendarWriteOutcome.NoCopy, unknownOwner.Outcome);
        Assert.Equal(CalendarWriteOutcome.CalendarNotWritable, add.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task The_organizer_does_not_write_back_an_answer()
    {
        var server = new FakeCalDav();
        server.Put(server.AddCalendar("work"), "a.ics", CalendarTesting.Event("mine", "Mine"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        string invitation = CalendarTesting.Event("mine", "Mine", "REQUEST").Replace("mailto:" + CalendarTesting.Organizer, "mailto:" + CalendarTesting.Me, StringComparison.Ordinal);

        CalendarWriteResult result = await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, invitation, InviteAnswer.Accepted, null), _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.OrganizerIsMe, result.Outcome);
    }

    [Fact]
    public async Task A_conflict_reads_the_new_version_back_and_reapplies_the_answer_once()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        string invitation = CalendarTesting.Event("sync-uid", "Sync", "REQUEST");
        await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, invitation, InviteAnswer.Accepted, null), _cancellationToken);

        // 另一個用戶端在這一輪的同步之後、寫入之前修改了副本
        bool changed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !changed)
            {
                changed = true;
                server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync", extra: "LOCATION:Room 2\r\n"));
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT"));
        string stored = work.Resources["copy.ics"].Content;
        Assert.Contains("LOCATION:Room 2", stored, StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=ACCEPTED", MyAttendee(stored), StringComparison.Ordinal);
        Assert.Equal(0, fixture.Count("calendar_change"));
        Assert.Equal("Room 2", fixture.Scalar<string>("SELECT location FROM calendar_event"));
    }

    [Fact]
    public async Task Five_rounds_of_conflicts_put_the_answer_in_attention_and_restore_the_server_version()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, new MessageId(7)), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(412) : null;

        for (int round = 1; round <= 4; round++)
        {
            await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
            Assert.Equal(round, fixture.Scalar<long>("SELECT attempts FROM calendar_change WHERE state = 'pending'"));
        }

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(CalendarWriteProblemReason.RepeatedConflicts, problem.Reason);
        Assert.Equal(CalendarWriteKind.WriteBackAnswer, problem.Kind);
        Assert.Equal("Sync", problem.Summary);
        Assert.Equal(new MessageId(7), problem.SourceMessage);
        Assert.Equal("needs_action", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));

        server.Intercept = null;
        await fixture.Writes.RetryAsync(problem.Change, _cancellationToken);
        Assert.Equal("accepted", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Contains("PARTSTAT=ACCEPTED", MyAttendee(work.Resources["copy.ics"].Content), StringComparison.Ordinal);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }

    [Fact]
    public async Task A_later_answer_waits_while_an_earlier_one_for_the_same_copy_is_deferred()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        string invitation = CalendarTesting.Event("sync-uid", "Sync", "REQUEST");
        await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, invitation, InviteAnswer.Accepted, null), _cancellationToken);
        await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, invitation, InviteAnswer.Declined, null), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(412) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        // 第一筆送出與重新套用各一次之後留到下一輪；第二筆沒有送出，所以下一輪不會被較舊的答案蓋掉
        Assert.Equal(2, server.Server.Requests.Count(request => request.Method == "PUT"));
        Assert.Equal([1L, 0L], fixture.Storage.Connection.Query<long>("SELECT attempts FROM calendar_change ORDER BY id"));
        Assert.Equal("declined", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));
    }

    [Fact]
    public async Task A_copy_deleted_on_the_server_abandons_the_answer_and_removes_the_copy()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(404) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteProblemReason.CopyDeleted, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
        Assert.Equal(0, fixture.Count("calendar_resource"));
    }

    [Fact]
    public async Task A_rejected_write_is_abandoned_and_the_display_returns_to_the_server_version()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(403) : null;

        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(CalendarWriteProblemReason.Rejected, problem.Reason);
        Assert.Equal("403", problem.ServerDetail);
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM calendar_resource WHERE local_content IS NOT NULL"));
        Assert.Equal("needs_action", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));

        await fixture.Writes.DiscardAsync(problem.Change, _cancellationToken);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
    }

    [Fact]
    public async Task A_calendar_that_became_read_only_before_sending_is_not_written()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);

        work.ReadOnly = true;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.DoesNotContain(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(CalendarWriteProblemReason.NotWritable, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
    }

    [Fact]
    public async Task A_copy_with_an_attendee_that_is_not_a_mail_address_is_written_with_that_line_unchanged()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync", extra: "ATTENDEE;CN=Room:urn:x-uid:room-1\r\n"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        CalendarWriteResult result = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, result.Outcome);
        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        string stored = work.Resources["copy.ics"].Content;
        Assert.Contains("\r\nATTENDEE;CN=Room:urn:x-uid:room-1\r\n", stored, StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=ACCEPTED", MyAttendee(stored), StringComparison.Ordinal);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal("accepted", fixture.Scalar<string>("SELECT my_participation FROM calendar_event"));
    }

    [Fact]
    public async Task A_copy_whose_new_version_has_a_broken_structure_is_not_written_and_needs_attention()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarWriteResult result = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);

        // 另一個用戶端在寫入之前改成了 BEGIN 與 END 不成對的內容：衝突後讀回的新版本無法逐行修改
        bool changed = false;
        server.Intercept = request =>
        {
            if (request.Method == "PUT" && !changed)
            {
                changed = true;
                server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync").Replace("END:VEVENT\r\n", "END:VEVENT\r\nEND:VEVENT\r\n", StringComparison.Ordinal));
            }

            return null;
        };
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, result.Outcome);
        Assert.Single(server.Server.Requests, request => request.Method == "PUT");
        Assert.Equal(CalendarWriteProblemReason.UnsafeContent, Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken)).Reason);
        Assert.Contains("END:VEVENT\r\nEND:VEVENT\r\n", work.Resources["copy.ics"].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Intents_are_kept_but_not_sent_while_the_restore_hold_is_in_place()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        var hold = new TestRestoreHold(held: true);
        await using var fixture = new CalendarFixture(server, hold);
        await fixture.Store.EnableAsync(
            fixture.Account,
            new Infrastructure.Calendar.Storage.CalendarAccountSettings(true, server.Start, null),
            [],
            _cancellationToken);
        await fixture.Store.ReconcileAsync(fixture.Account, [Listed(server, work)], _cancellationToken);
        Infrastructure.Calendar.Storage.StoredCalendar calendar = Assert.Single(await fixture.Store.GetCalendarsAsync(fixture.Account, _cancellationToken));
        await fixture.Store.WriteServerResourcesAsync(
            calendar.Id,
            fixture.Account,
            [new Infrastructure.Calendar.Storage.ServerResource(server.Url(work.Path + "copy.ics"), work.Resources["copy.ics"].ETag, work.Resources["copy.ics"].Content)],
            _cancellationToken);

        CalendarWriteResult result = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, result.Outcome);
        Assert.Equal(CalendarSyncState.PausedAfterRestore, status.State);
        Assert.Empty(server.Server.Requests);
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM calendar_change WHERE state = 'pending'"));

        await hold.ReleaseAsync(_cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Contains("PARTSTAT=ACCEPTED", MyAttendee(work.Resources["copy.ics"].Content), StringComparison.Ordinal);
    }

    private static CalendarWindow Window => new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));

    private static Infrastructure.Calendar.Storage.ListedCalendar Listed(FakeCalDav server, FakeCalendar calendar) =>
        new(
            server.Url(calendar.Path),
            calendar.Name,
            string.Empty,
            null,
            IsReadOnly: false,
            CalendarOwnership.Mine,
            [],
            null,
            Infrastructure.Calendar.Storage.CalendarCapabilities.Unknown(canWrite: true),
            SupportsSyncReport: false);

    /// <summary>原文中我的 <c>ATTENDEE</c> 那一行（展開摺行之後）。</summary>
    private static string MyAttendee(string text) =>
        Regex.Replace(text, "\r\n[ \t]", string.Empty).Split("\r\n").Single(line => line.StartsWith("ATTENDEE", StringComparison.Ordinal) && line.EndsWith("mailto:" + CalendarTesting.Me, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\.ics$")]
    private static partial Regex ResourceName();
}
