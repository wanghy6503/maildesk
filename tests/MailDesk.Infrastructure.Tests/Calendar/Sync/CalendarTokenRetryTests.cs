using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>以 access token 驗證的帳號被拒時：丟棄權杖並立即重做一次，之後才依帳密被拒的規則等 30 秒、120 秒，再需要重新登入。</summary>
public sealed class CalendarTokenRetryTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rejected_access_token_is_discarded_and_retried_at_once_before_the_password_rule_applies()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var access = new TokenAccountAccess(new FakeAccountAccess(server.Start));
        await using var fixture = new CalendarFixture(server, access: access);
        await fixture.EnableAndSyncAsync();
        server.Intercept = _ => Replies.Status(401);

        var states = new List<CalendarSyncStatus>();
        for (int round = 0; round < 4; round++)
        {
            states.Add(await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken));
        }

        Assert.Equal(CalendarTesting.Now, states[0].NextAttemptAt);
        Assert.Equal(CalendarTesting.Now.AddSeconds(30), states[1].NextAttemptAt);
        Assert.Equal(CalendarTesting.Now.AddSeconds(120), states[2].NextAttemptAt);
        Assert.Equal(CalendarSyncState.NeedsSignIn, states[3].State);
        Assert.Equal(4, access.Rejections);
    }

    [Fact]
    public async Task A_new_token_accepted_on_the_immediate_retry_finishes_the_sync()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        var access = new TokenAccountAccess(new FakeAccountAccess(server.Start));
        await using var fixture = new CalendarFixture(server, access: access);
        await fixture.EnableAndSyncAsync();
        int rejected = 0;
        server.Intercept = _ => rejected++ == 0 ? Replies.Status(401) : null;

        CalendarSyncStatus first = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        CalendarSyncStatus second = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarTesting.Now, first.NextAttemptAt);
        Assert.NotEqual(CalendarSyncState.NeedsSignIn, second.State);
        Assert.Null(second.Error);
        Assert.Equal(1, access.Rejections);
    }

    /// <summary>以 access token 驗證的帳號（連線本身沿用 Basic 的假伺服器）。</summary>
    private sealed class TokenAccountAccess(FakeAccountAccess inner) : ICalendarAccountAccess
    {
        public int Rejections { get; private set; }

        public Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default) => inner.GetAsync(account, cancellationToken);

        public void RejectToken(AccountId account) => Rejections++;

        public bool UsesAccessToken(AccountId account) => true;
    }
}
