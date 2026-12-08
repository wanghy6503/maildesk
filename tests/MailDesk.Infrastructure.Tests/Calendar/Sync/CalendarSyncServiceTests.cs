using System.Net;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Restore;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>
/// 行事曆同步對行程內的假伺服器：開啟時的探索與建立、初次與增量同步、只支援待辦的集合略過、擁有者的判斷、
/// 行事曆消失、暫時錯誤的退避與 <c>Retry-After</c>、帳密被拒、還原後的暫停與關閉同步的刪除。
/// </summary>
public sealed class CalendarSyncServiceTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Enabling_discovers_the_event_calendars_and_the_first_round_stores_their_events()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.AddCalendar("home");
        server.AddCalendar("tasks").TodoOnly = true;
        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning"));
        server.Put(work, "b.ics", CalendarTesting.Event("b", "Review"));
        await using var fixture = new CalendarFixture(server);

        CalendarEnableResult enabled = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(new CalendarEnableResult(CalendarEnableOutcome.Enabled, 2), enabled);
        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Equal(CalendarTesting.Now, status.LastCompletedAt);
        Assert.True(await fixture.Sync.IsEnabledAsync(fixture.Account, _cancellationToken));
        Assert.Equal(["home", "work"], (await fixture.Directory.GetCalendarsAsync(_cancellationToken)).Select(calendar => calendar.Name).Order());
        Assert.Equal(["Planning", "Review"], fixture.Storage.Connection.Query<string>("SELECT summary FROM calendar_event ORDER BY summary"));
        Assert.Equal("accepted", fixture.Scalar<string>("SELECT json_extract(attendees, '$[1].participation') FROM calendar_event WHERE uid = 'a'"));
        Assert.Equal("needs_action", fixture.Scalar<string>("SELECT my_participation FROM calendar_event WHERE uid = 'a'"));
    }

    [Fact]
    public async Task Later_rounds_apply_additions_changes_and_deletions_from_the_server()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning"));
        server.Put(work, "b.ics", CalendarTesting.Event("b", "Review"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        var changed = new List<CalendarResourceId>();
        fixture.Store.Changed += (_, e) => changed.AddRange(e.Resources);

        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning (moved)"));
        FakeCalDav.Delete(work, "b.ics");
        server.Put(work, "c.ics", CalendarTesting.Event("c", "Lunch"));
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Equal(["Lunch", "Planning (moved)"], fixture.Storage.Connection.Query<string>("SELECT summary FROM calendar_event ORDER BY summary"));
        Assert.Equal(2, fixture.Count("calendar_resource"));
        Assert.Equal(3, changed.Distinct().Count());
        Assert.Equal(0, fixture.Scalar<long>("SELECT sync_report FROM calendar"));
        Assert.NotNull(fixture.Scalar<string?>("SELECT ctag FROM calendar"));
    }

    [Fact]
    public async Task An_unreadable_or_too_large_resource_is_counted_without_affecting_the_others()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "good.ics", CalendarTesting.Event("good", "Fine"));
        server.Put(work, "broken.ics", "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:no uid\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        server.Put(work, "huge.ics", CalendarTesting.Event("huge", "Huge", extra: "DESCRIPTION:" + new string('x', 1_100_000) + "\r\n"));
        await using var fixture = new CalendarFixture(server);

        CalendarSyncStatus status = await fixture.EnableAndSyncAsync();

        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Equal(
            ["readable", "too_large", "unreadable"],
            fixture.Storage.Connection.Query<string>("SELECT status FROM calendar_resource ORDER BY status"));
        Assert.Equal("Fine", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM calendar_resource WHERE status = 'too_large' AND content IS NOT NULL"));
    }

    [Fact]
    public async Task Ownership_follows_the_owner_property_the_home_set_and_sharing_marks()
    {
        var server = new FakeCalDav();
        server.AddCalendar("mine").Owner = "/u/me/";
        server.AddCalendar("theirs").Owner = "/u/someone/";
        server.AddCalendar("plain");
        server.AddCalendar("shared").SharedIn = true;
        server.AddCalendar("elsewhere", "/other/elsewhere/");
        await using var fixture = new CalendarFixture(server);

        await fixture.EnableAndSyncAsync();

        Dictionary<string, CalendarOwnership> owners = (await fixture.Directory.GetCalendarsAsync(_cancellationToken)).ToDictionary(calendar => calendar.Name, calendar => calendar.Ownership);
        Assert.Equal(CalendarOwnership.Mine, owners["mine"]);
        Assert.Equal(CalendarOwnership.Others, owners["theirs"]);
        Assert.Equal(CalendarOwnership.Mine, owners["plain"]);
        Assert.Equal(CalendarOwnership.Unknown, owners["shared"]);
        Assert.Equal(CalendarOwnership.Unknown, owners["elsewhere"]);
    }

    [Fact]
    public async Task Server_colors_are_normalized_and_local_colors_and_hiding_survive_a_resync()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work").Color = "#ff8800cc";
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo work = Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken));
        Assert.Equal("#FF8800", work.Color);

        await fixture.Directory.SetColorAsync(work.Id, "#112233", _cancellationToken);
        await fixture.Directory.SetHiddenAsync(work.Id, true, _cancellationToken);
        await fixture.Sync.DisableAsync(fixture.Account, _cancellationToken);
        await fixture.EnableAndSyncAsync();

        CalendarInfo again = Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken));
        Assert.NotEqual(work.Id, again.Id);
        Assert.Equal("#112233", again.Color);
        Assert.True(again.IsHidden);
        await fixture.Directory.SetColorAsync(again.Id, null, _cancellationToken);
        Assert.Equal("#FF8800", Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken)).Color);
    }

    [Fact]
    public async Task A_calendar_that_disappears_from_the_server_is_removed_with_its_resources()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.AddCalendar("home");
        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        server.Calendars.TryRemove(work.Path, out _);
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Equal("home", Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken)).Name);
        Assert.Equal(0, fixture.Count("calendar_resource"));
        Assert.Equal(0, fixture.Count("calendar_event"));
    }

    [Fact]
    public async Task A_data_error_in_one_calendar_does_not_stop_the_others()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        FakeCalendar home = server.AddCalendar("home");
        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning"));
        server.Put(home, "b.ics", CalendarTesting.Event("b", "Dinner"));
        server.Intercept = request => request.Method == "PROPFIND" && request.Uri.AbsolutePath == work.Path && request.Header("Depth") == "0"
            ? Replies.Status(403)
            : null;
        await using var fixture = new CalendarFixture(server);

        CalendarSyncStatus status = await fixture.EnableAndSyncAsync();

        Assert.Equal("Dinner", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(1, status.ConsecutiveFailures);
        Assert.Equal(MailErrorReason.AccessBlocked, status.Error?.Reason);
    }

    [Fact]
    public async Task A_busy_server_is_retried_after_its_retry_after_capped_at_one_hour()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();

        TimeSpan retryAfter = TimeSpan.FromSeconds(120);
        server.Intercept = _ => Busy(retryAfter);
        CalendarSyncStatus waiting = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        retryAfter = TimeSpan.FromHours(3);
        CalendarSyncStatus capped = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Waiting, waiting.State);
        Assert.Equal(CalendarTesting.Now.AddSeconds(120), waiting.NextAttemptAt);
        Assert.Equal(CalendarTesting.Now.AddHours(1), capped.NextAttemptAt);
        Assert.Equal(MailErrorReason.ServerUnavailable, capped.Error?.Reason);
    }

    [Fact]
    public async Task Transient_errors_without_retry_after_back_off_exponentially()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        server.Intercept = _ => Replies.Status(500);

        // 第 n 次連續失敗等待 5 秒 × 2^(n−1) 乘上 0.5 到 1 之間的亂數（測試的亂數是 0.5，所以是 0.75 倍）
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Waiting, status.State);
        Assert.Equal(CalendarTesting.Now.AddSeconds(3.75), status.NextAttemptAt);
        Assert.Equal(1, status.ConsecutiveFailures);
    }

    [Fact]
    public async Task Rejected_credentials_are_retried_twice_and_then_need_a_new_sign_in()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var access = new FakeAccountAccess(server.Start);
        await using var fixture = new CalendarFixture(server, access: access);
        await fixture.EnableAndSyncAsync();
        server.Intercept = _ => Replies.Status(401);

        var states = new List<CalendarSyncStatus>();
        for (int round = 0; round < 3; round++)
        {
            states.Add(await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken));
        }

        Assert.Equal(CalendarTesting.Now.AddSeconds(30), states[0].NextAttemptAt);
        Assert.Equal(CalendarTesting.Now.AddSeconds(120), states[1].NextAttemptAt);
        Assert.Equal(CalendarSyncState.NeedsSignIn, states[2].State);
        Assert.True(states[2].NeedsAttention);
        Assert.Equal(1, access.Rejections);
    }

    [Fact]
    public async Task Nothing_is_synced_or_enabled_while_the_restore_hold_is_in_place()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var hold = new HeldOnDemand(new TestRestoreHold(held: false));
        await using var fixture = new CalendarFixture(server, hold);
        await fixture.EnableAndSyncAsync();
        int requests = server.Server.Requests.Count;
        hold.Held = true;

        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.PausedAfterRestore, status.State);
        Assert.Equal(requests, server.Server.Requests.Count);
    }

    [Fact]
    public async Task Enabling_during_the_restore_hold_is_refused_without_contacting_the_server()
    {
        var server = new FakeCalDav();
        await using var fixture = new CalendarFixture(server, new TestRestoreHold(held: true));

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.PausedAfterRestore, result.Outcome);
        Assert.Empty(server.Server.Requests);
        Assert.False(await fixture.Sync.IsEnabledAsync(fixture.Account, _cancellationToken));
    }

    [Fact]
    public async Task Disabling_deletes_the_calendars_resources_events_and_intents_in_one_step()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "a.ics", CalendarTesting.Event("a", "Planning"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken));
        await fixture.Writes.WriteBackAnswerAsync(new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("a", "Planning", "REQUEST"), Core.Invites.InviteAnswer.Accepted, null), _cancellationToken);
        Assert.Equal(new CalendarDisableImpact(1, 1, 1), await fixture.Sync.GetDisableImpactAsync(fixture.Account, _cancellationToken));

        await fixture.Sync.DisableAsync(fixture.Account, _cancellationToken);

        foreach (string table in new[] { "calendar", "calendar_resource", "calendar_event", "calendar_change" })
        {
            Assert.Equal(0, fixture.Count(table));
        }

        Assert.False(await fixture.Sync.IsEnabledAsync(fixture.Account, _cancellationToken));
        Assert.NotEqual(default, calendar.Id);
    }

    [Fact]
    public async Task A_user_entered_address_must_be_https()
    {
        await using var fixture = new CalendarFixture();

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, new Uri("http://dav.example.com/"), null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.HttpsRequired, result.Outcome);
        Assert.Empty(fixture.Server.Server.Requests);
    }

    [Fact]
    public async Task A_service_record_on_another_domain_stops_before_any_credentials_are_sent()
    {
        await using var fixture = OnServiceRecord();

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal((CalendarEnableOutcome.HostConfirmationRequired, "dav.example.net"), (result.Outcome, result.Host));
        Assert.Empty(fixture.Server.Server.Requests);
        Assert.False(await fixture.Sync.IsEnabledAsync(fixture.Account, _cancellationToken));
    }

    [Fact]
    public async Task A_confirmed_host_from_a_service_record_is_used_to_enable_sync()
    {
        await using var fixture = OnServiceRecord();

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, "dav.example.net", _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.Enabled, result.Outcome);
        Assert.Equal("dav.example.net", fixture.Server.Server.Requests[0].Uri.Host);
    }

    [Fact]
    public async Task Rejected_credentials_while_enabling_keep_sync_off()
    {
        var server = new FakeCalDav { Intercept = _ => Replies.Status(401) };
        await using var fixture = new CalendarFixture(server);

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.CredentialRejected, result.Outcome);
        Assert.False(await fixture.Sync.IsEnabledAsync(fixture.Account, _cancellationToken));
        Assert.Equal(0, fixture.Count("calendar"));
    }

    /// <summary>帳號沒有供應者描述的端點，DNS 服務紀錄把行事曆服務指到另一個網域的主機。</summary>
    private static CalendarFixture OnServiceRecord()
    {
        var server = new FakeCalDav(origin: "https://dav.example.net");
        var dns = new FakeDns();
        dns.Services["_caldavs._tcp.example.com"] = [new DnsServiceRecord("dav.example.net", 443, 0, 0)];
        var access = new FakeAccountAccess(server.Start)
        {
            Override = new CalendarAccountConnection(CalendarProvider.Generic, CalendarTesting.Me, null, DavTesting.Basic(), []),
        };
        return new CalendarFixture(server, access: access, dns: dns);
    }

    private static HttpResponseMessage Busy(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
        return response;
    }

    /// <summary>可以在測試中途開始暫停的替身（產品的暫停解除之後不能再回到暫停；這裡只用來模擬還原後第一次開啟的狀態）。</summary>
    private sealed class HeldOnDemand(TestRestoreHold inner) : Core.Restore.IRestoreHold
    {
        public bool Held { get; set; }

        public Core.Restore.RestoreHoldState State => inner.State;

        public bool IsHeld => Held;

        public IDisposable Subscribe(Action<Core.Restore.RestoreHoldState> handler) => inner.Subscribe(handler);

        public Task ReleaseAsync(CancellationToken cancellationToken = default) => inner.ReleaseAsync(cancellationToken);
    }
}
