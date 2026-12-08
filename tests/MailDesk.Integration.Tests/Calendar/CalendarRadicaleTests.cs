using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 行事曆的同步與寫入對真實的 CalDAV 伺服器（Radicale）：探索兩個行事曆、初次與增量同步、權杖失效時退回比對、
/// 無法解讀的資源不影響其他資源；加入行事曆（<c>If-None-Match: *</c>）、寫回回覆狀態（<c>If-Match</c>）、
/// 其他用戶端先修改時衝突並重新套用、伺服器已有相同 <c>UID</c> 時改為寫回、只針對某一次的回覆只改那一次，
/// 以及與會者不是 <c>mailto:</c> 位址（<c>urn:x-uid:</c>、主體的網址）的副本寫回時那些行不變。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarRadicaleTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task Two_calendars_are_discovered_synced_and_kept_up_to_date_even_after_the_sync_token_is_rejected()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        Uri home = await Server.CreateCalendarAsync(environment.Dav, "home", "Home", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "a.ics"), CalendarFiles.Event(environment.Me, "a", "Planning"), "text/calendar", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "b.ics"), CalendarFiles.Event(environment.Me, "b", "Review"), "text/calendar", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(home, "c.ics"), CalendarFiles.Event(environment.Me, "c", "Dinner"), "text/calendar", _cancellationToken);

        CalendarEnableResult enabled = await environment.EnableAndSyncAsync();

        Assert.Equal(2, enabled.Calendars);
        IReadOnlyList<CalendarInfo> calendars = await environment.Directory.GetCalendarsAsync(_cancellationToken);
        Assert.Equal(["Home", "Work"], calendars.Select(calendar => calendar.Name).Order());
        Assert.All(calendars, calendar => Assert.Equal(CalendarOwnership.Mine, calendar.Ownership));
        Assert.Equal(["Dinner", "Planning", "Review"], await Summaries(environment));
        Assert.All(await environment.QueryAsync<string?>("SELECT sync_token FROM calendar"), Assert.NotNull);

        // 增量：修改、刪除與新增
        await Server.PutAsync(environment.Dav, new Uri(work, "a.ics"), CalendarFiles.Event(environment.Me, "a", "Planning (moved)"), "text/calendar", _cancellationToken);
        await Server.DeleteAsync(environment.Dav, new Uri(work, "b.ics"), _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(home, "d.ics"), CalendarFiles.Event(environment.Me, "d", "Lunch"), "text/calendar", _cancellationToken);
        Assert.Equal(CalendarSyncState.Idle, (await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken)).State);
        Assert.Equal(["Dinner", "Lunch", "Planning (moved)"], await Summaries(environment));

        // 伺服器不認得保存的權杖（403 加 valid-sync-token）時捨棄它，以 getetag 比對，結果仍然完整
        await environment.ExecuteAsync("UPDATE calendar SET sync_token = 'http://radicale.org/ns/sync/0000000000000000000000000000000000000000'");
        await Server.PutAsync(environment.Dav, new Uri(work, "e.ics"), CalendarFiles.Event(environment.Me, "e", "Retro"), "text/calendar", _cancellationToken);
        Assert.Equal(CalendarSyncState.Idle, (await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken)).State);
        Assert.Equal(["Dinner", "Lunch", "Planning (moved)", "Retro"], await Summaries(environment));
        Assert.DoesNotContain("http://radicale.org/ns/sync/0000000000000000000000000000000000000000", await environment.QueryAsync<string?>("SELECT sync_token FROM calendar"));
    }

    [Fact]
    public async Task A_resource_that_cannot_be_read_is_counted_and_does_not_affect_the_others()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "good.ics"), CalendarFiles.Event(environment.Me, "good", "Fine"), "text/calendar", _cancellationToken);

        // 伺服器接受、但其中沒有任何事件（只有待辦）的資源
        await Server.PutAsync(
            environment.Dav,
            new Uri(work, "todo.ics"),
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\nBEGIN:VTODO\r\nUID:todo\r\nDTSTAMP:20261201T000000Z\r\nSUMMARY:Task\r\nEND:VTODO\r\nEND:VCALENDAR\r\n",
            "text/calendar",
            _cancellationToken);

        await environment.EnableAndSyncAsync();

        Assert.Equal(["readable", "unreadable"], (await environment.QueryAsync<string>("SELECT status FROM calendar_resource")).Order());
        Assert.Equal(["Fine"], await Summaries(environment));
    }

    [Fact]
    public async Task Adding_to_the_calendar_creates_a_new_randomly_named_resource_with_my_answer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Writes.GetWritableCalendarsAsync(environment.Account, _cancellationToken));

        CalendarWriteResult queued = await environment.Writes.AddToCalendarAsync(
            new CalendarAddRequest(environment.Account, calendar.Id, CalendarFiles.Event(environment.Me, "kickoff", "Kickoff", "REQUEST"), InviteAnswer.Accepted, null),
            _cancellationToken);
        CalendarSyncStatus status = await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        Assert.Equal(CalendarSyncState.Idle, status.State);
        Uri created = Assert.Single(await environment.ListAsync(work));
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\.ics$", created.Segments[^1]);
        DavResourceResult stored = await environment.GetAsync(created);
        Assert.Empty(CalendarFiles.Lines(stored.Content!, "METHOD"));
        string me = Assert.Single(CalendarFiles.Lines(stored.Content!, "ATTENDEE"));
        Assert.Contains("PARTSTAT=ACCEPTED", me, StringComparison.Ordinal);
        Assert.DoesNotContain("RSVP", me, StringComparison.Ordinal);
        Assert.Single(CalendarFiles.Lines(stored.Content!, "X-MAILDESK-TEST"));
        Assert.Equal([stored.ETag], await environment.QueryAsync<string?>("SELECT etag FROM calendar_resource"));
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_change"));
    }

    [Fact]
    public async Task The_answer_is_written_back_with_if_match_and_reapplied_after_another_client_changed_the_copy()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        var copy = new Uri(work, "copy.ics");
        await Server.PutAsync(environment.Dav, copy, CalendarFiles.Event(environment.Me, "standup", "Standup"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        string invitation = CalendarFiles.Event(environment.Me, "standup", "Standup", "REQUEST");

        CalendarWriteResult queued = await environment.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(environment.Account, invitation, InviteAnswer.Declined, null), _cancellationToken);

        // 另一個用戶端在我們同步之後修改了副本：送出時以舊的 ETag 衝突，讀回新版本後重新套用
        string otherETag = await Server.PutAsync(
            environment.Dav, copy, CalendarFiles.Event(environment.Me, "standup", "Standup", extra: "LOCATION:Room 7\r\n"), "text/calendar", _cancellationToken);
        CalendarSendResult sent = await environment.SendWithoutSyncAsync();

        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        Assert.Equal(new CalendarSendResult(CalendarSendStop.Completed, 1), sent);
        DavResourceResult stored = await environment.GetAsync(copy);
        Assert.NotEqual(otherETag, stored.ETag);
        Assert.Contains("PARTSTAT=DECLINED", Assert.Single(CalendarFiles.Lines(stored.Content!, "ATTENDEE")), StringComparison.Ordinal);
        Assert.Single(CalendarFiles.Lines(stored.Content!, "LOCATION:Room 7"));
        Assert.Single(CalendarFiles.Lines(stored.Content!, "X-MAILDESK-TEST"));
        Assert.Equal([stored.ETag], await environment.QueryAsync<string?>("SELECT etag FROM calendar_resource"));
        Assert.Equal(["Room 7|declined"], await environment.QueryAsync<string>("SELECT location || '|' || my_participation FROM calendar_event"));
    }

    [Fact]
    public async Task Adding_an_event_the_server_already_has_under_another_name_turns_into_an_answer_on_that_copy()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Writes.GetWritableCalendarsAsync(environment.Account, _cancellationToken));
        await environment.Writes.AddToCalendarAsync(
            new CalendarAddRequest(environment.Account, calendar.Id, CalendarFiles.Event(environment.Me, "offsite", "Offsite", "REQUEST"), InviteAnswer.Tentative, null),
            _cancellationToken);

        // 送出之前，另一個用戶端已經把同一個事件放進這個行事曆：伺服器以 no-uid-conflict 拒絕新的資源
        var other = new Uri(work, "other-client.ics");
        await Server.PutAsync(environment.Dav, other, CalendarFiles.Event(environment.Me, "offsite", "Offsite"), "text/calendar", _cancellationToken);
        CalendarSendResult first = await environment.SendWithoutSyncAsync();
        Assert.Equal(CalendarSendStop.Completed, first.Stop);
        Assert.Equal([1L], await environment.QueryAsync<long>("SELECT attempts FROM calendar_change"));

        // 下一輪的同步取得那份副本，意圖改為寫回它的回覆狀態
        CalendarSyncStatus status = await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Equal([other], await environment.ListAsync(work));
        Assert.Contains("PARTSTAT=TENTATIVE", Assert.Single(CalendarFiles.Lines((await environment.GetAsync(other)).Content!, "ATTENDEE")), StringComparison.Ordinal);
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_change"));
        Assert.Equal([1L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_resource"));
    }

    [Fact]
    public async Task An_answer_to_a_single_occurrence_changes_only_that_occurrence()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        var copy = new Uri(work, "weekly.ics");
        await Server.PutAsync(environment.Dav, copy, CalendarFiles.Weekly(environment.Me, "weekly"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();

        CalendarWriteResult queued = await environment.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(environment.Account, CalendarFiles.Occurrence(environment.Me, "weekly"), InviteAnswer.Accepted, null), _cancellationToken);
        await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        string stored = (await environment.GetAsync(copy)).Content!;
        IReadOnlyList<string> attendees = CalendarFiles.Lines(stored, "ATTENDEE");
        Assert.Equal(2, attendees.Count);
        Assert.Single(attendees, line => line.Contains("PARTSTAT=NEEDS-ACTION", StringComparison.Ordinal));
        Assert.Single(attendees, line => line.Contains("PARTSTAT=ACCEPTED", StringComparison.Ordinal));
        Assert.Single(CalendarFiles.Lines(stored, "RECURRENCE-ID"), line => line.EndsWith("20261214T090000Z", StringComparison.Ordinal));
        Assert.Single(CalendarFiles.Lines(stored, "RRULE"));
        Assert.Equal(
            ["|needs_action", "I:2026-12-14T09:00:00.0000000+00:00|accepted"],
            (await environment.QueryAsync<string>("SELECT ifnull(recurrence_id, '') || '|' || my_participation FROM calendar_event")).Order());
    }

    [Fact]
    public async Task A_copy_with_attendees_that_are_not_mail_addresses_is_written_back_with_those_lines_unchanged()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        var copy = new Uri(work, "room.ics");
        string unusual = "ATTENDEE;CN=Room 1;CUTYPE=ROOM;PARTSTAT=ACCEPTED:urn:x-uid:room-1\r\nATTENDEE;CN=Principal;PARTSTAT=NEEDS-ACTION:https://example.com/principals/users/someone/\r\n";
        await Server.PutAsync(environment.Dav, copy, CalendarFiles.Event(environment.Me, "room", "Room booking", extra: unusual), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();

        // 伺服器保存的寫法（它可能重新排列或摺行）才是比較的基準
        List<string> before = Others(CalendarFiles.Lines((await environment.GetAsync(copy)).Content!, "ATTENDEE"), environment.Me);
        Assert.Equal(2, before.Count);

        CalendarWriteResult queued = await environment.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(environment.Account, CalendarFiles.Event(environment.Me, "room", "Room booking", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);
        await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, queued.Outcome);
        IReadOnlyList<string> after = CalendarFiles.Lines((await environment.GetAsync(copy)).Content!, "ATTENDEE");
        Assert.Equal(before, Others(after, environment.Me));
        Assert.Contains("PARTSTAT=ACCEPTED", Assert.Single(after, line => line.Contains(environment.Me, StringComparison.OrdinalIgnoreCase)), StringComparison.Ordinal);
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_change"));
        Assert.Equal(["accepted"], await environment.QueryAsync<string>("SELECT my_participation FROM calendar_event"));
    }

    /// <summary>不是我的與會者行。</summary>
    private static List<string> Others(IReadOnlyList<string> attendees, string me) =>
        [.. attendees.Where(line => !line.Contains(me, StringComparison.OrdinalIgnoreCase))];

    private static async Task<IReadOnlyList<string>> Summaries(CalendarRadicaleEnvironment environment) =>
        [.. (await environment.QueryAsync<string>("SELECT summary FROM calendar_event")).Order()];
}
