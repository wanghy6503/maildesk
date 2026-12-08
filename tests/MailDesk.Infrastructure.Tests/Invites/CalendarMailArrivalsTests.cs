using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 收到新郵件時，只有含行事曆部分的郵件所屬的帳號被通知提早同步行事曆；新郵件的事件在提交之前引發，
/// 所以查詢等到下一個提交之後才進行；停止之後不再通知。
/// </summary>
public sealed class CalendarMailArrivalsTests
{
    [Fact]
    public async Task Only_new_mail_with_a_calendar_part_wakes_the_calendar_sync_of_its_account_after_the_next_commit()
    {
        await using InviteFixture fixture = await InviteFixture.CreateAsync();
        StoredMessage invitation = await fixture.ReceiveAsync(InviteSamples.Request());
        StoredMessage plain = await fixture.ReceiveAsync(InviteSamples.Request(), inline: false);
        StoredMessage attached = await fixture.ReceiveAsync(InviteSamples.Request(), inline: false, attachment: true);
        var watch = new FakeNewMailWatch();
        var woken = new TaskCompletionSource<AccountId>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var arrivals = new CalendarMailArrivals(watch, fixture.Compose.Database, fixture.Compose.Storage, account =>
        {
            Interlocked.Increment(ref calls);
            woken.TrySetResult(account);
        }, NullLogger<CalendarMailArrivals>.Instance);
        await arrivals.StartAsync(InviteFixture.Token);

        watch.Raise(plain.Id, invitation.Id, attached.Id);
        await Task.Delay(TimeSpan.FromMilliseconds(200), InviteFixture.Token);
        Assert.Equal(0, Volatile.Read(ref calls));

        // 任何一個提交之後才查詢先前到達的郵件
        await fixture.ReceiveAsync(InviteSamples.Request(), inline: false);

        Assert.Equal(fixture.Account.Id, await woken.Task.WaitAsync(TimeSpan.FromSeconds(10), InviteFixture.Token));
        await arrivals.StopAsync(InviteFixture.Token);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.False(watch.HasHandlers);
    }

    private sealed class FakeNewMailWatch : INewMailWatch
    {
        public event EventHandler<NewMailArrivedEventArgs>? Arrived;

        public event EventHandler? Changed;

        public bool HasHandlers => Arrived is not null;

        public void Raise(params MessageId[] messages) => Arrived?.Invoke(this, new NewMailArrivedEventArgs(messages));

        public ValueTask<IReadOnlyList<NewMailFacts>> ReadAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return ValueTask.FromResult<IReadOnlyList<NewMailFacts>>([]);
        }
    }
}
