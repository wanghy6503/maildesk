using System.Net;
using System.Net.Http.Headers;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.Restore;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>
/// 同步迴圈的時機（以手動推進的時間）：開始時立即同步、之後每 15 分鐘；退避中只有立即同步可以提前，
/// 開啟檢視與新的意圖等到預定的時間；還原後的暫停解除時開始同步。
/// </summary>
/// <remarks>測試的儲存只有一條連線，所以只在迴圈等待時推進時間或讀取資料。</remarks>
public sealed class CalendarSyncLoopTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_loop_syncs_at_start_and_every_fifteen_minutes_and_only_sync_now_skips_a_backoff()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var time = new ManualTimeProvider(CalendarTesting.Now);
        await using var fixture = new CalendarFixture(server, time: time);
        await fixture.EnableAndSyncAsync();

        int before = Rounds(server);
        await fixture.Sync.StartAsync(_cancellationToken);
        await WaitForRoundAsync(fixture, server, before);

        before = Rounds(server);
        time.Advance(CalendarSyncService.Interval);
        await WaitForRoundAsync(fixture, server, before);

        // 伺服器忙碌，要求 10 分鐘後再試
        server.Intercept = _ => Busy(TimeSpan.FromMinutes(10));
        before = Rounds(server);
        time.Advance(CalendarSyncService.Interval);
        CalendarSyncStatus waiting = await WaitForRoundAsync(fixture, server, before);
        Assert.Equal(CalendarSyncState.Waiting, waiting.State);

        before = Rounds(server);
        fixture.Sync.ViewOpened();
        fixture.Sync.ChangesQueued(fixture.Account);
        fixture.Sync.CalendarMailArrived(fixture.Account);
        await Task.Delay(TimeSpan.FromMilliseconds(300), _cancellationToken);
        Assert.Equal(before, Rounds(server));

        time.Advance(TimeSpan.FromMinutes(10));
        await WaitForRoundAsync(fixture, server, before);

        server.Intercept = null;
        before = Rounds(server);
        fixture.Sync.SyncNow(fixture.Account);
        CalendarSyncStatus synced = await WaitForRoundAsync(fixture, server, before);
        Assert.Equal(CalendarSyncState.Idle, synced.State);
        Assert.Equal(0, synced.ConsecutiveFailures);
    }

    [Fact]
    public async Task Sync_starts_when_the_restore_hold_is_released()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var hold = new TestRestoreHold(held: true);
        await using var fixture = new CalendarFixture(server, hold);
        await fixture.Store.EnableAsync(fixture.Account, new CalendarAccountSettings(true, server.Start, null), [], _cancellationToken);

        await fixture.Sync.StartAsync(_cancellationToken);
        await WaitForStateAsync(fixture, CalendarSyncState.PausedAfterRestore);
        Assert.Empty(server.Server.Requests);

        await hold.ReleaseAsync(_cancellationToken);
        await WaitForStateAsync(fixture, CalendarSyncState.Idle);

        Assert.NotEmpty(server.Server.Requests);
        Assert.Equal("work", Assert.Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken)).Name);
    }

    [Fact]
    public async Task Rejected_credentials_stop_the_loop_until_the_account_settings_change()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var time = new ManualTimeProvider(CalendarTesting.Now);
        await using var fixture = new CalendarFixture(server, time: time);
        await fixture.EnableAndSyncAsync();
        server.Intercept = _ => Replies.Status(401);

        int before = Rounds(server);
        await fixture.Sync.StartAsync(_cancellationToken);
        await WaitForRoundAsync(fixture, server, before);
        foreach (TimeSpan wait in new[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120) })
        {
            before = Rounds(server);
            time.Advance(wait);
            await WaitForRoundAsync(fixture, server, before);
        }

        Assert.Equal(CalendarSyncState.NeedsSignIn, fixture.Sync.GetStatuses().Single().State);

        // 使用者重新輸入密碼：帳號的設定改變，迴圈再試一次
        server.Intercept = null;
        before = Rounds(server);
        await Infrastructure.Storage.StorageWriterExtensions.ExecuteAsync(
            fixture.Storage,
            Infrastructure.Storage.WritePriority.Interactive,
            Infrastructure.Storage.ChangeOrigin.LocalAction,
            transaction => transaction.Changes.AccountChanged(fixture.Account),
            _cancellationToken);
        CalendarSyncStatus status = await WaitForRoundAsync(fixture, server, before);

        Assert.Equal(CalendarSyncState.Idle, status.State);
    }

    /// <summary>一輪開始時的第一個請求是探索：以它計算輪數。</summary>
    private static int Rounds(FakeCalDav server) =>
        server.Server.Requests.Count(request => request.Method == "PROPFIND" && request.Body?.Contains("current-user-principal", StringComparison.Ordinal) == true);

    private static HttpResponseMessage Busy(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        return response;
    }

    /// <summary>等到又開始了一輪、而且這一輪已經結束。</summary>
    private static async Task<CalendarSyncStatus> WaitForRoundAsync(CalendarFixture fixture, FakeCalDav server, int before)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            CalendarSyncStatus status = fixture.Sync.GetStatuses().Single();
            if (Rounds(server) > before && status.State != CalendarSyncState.Syncing)
            {
                return status;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for a sync round; last status: {status}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static async Task WaitForStateAsync(CalendarFixture fixture, CalendarSyncState state)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (fixture.Sync.GetStatuses() is not [{ } status] || status.State != state)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {state}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
