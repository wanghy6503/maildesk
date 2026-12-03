using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Downloads;

namespace MailDesk.Infrastructure.Tests.Downloads;

/// <summary>預抓失敗的退避：1 分鐘、10 分鐘、1 小時，之後這次執行不再預抓；成功時重來。</summary>
public sealed class PrefetchBackoffTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly MessageId Message = new(42);

    [Fact]
    public void Each_failure_blocks_the_message_for_the_next_delay_and_the_fourth_blocks_it_for_the_rest_of_the_run()
    {
        var backoff = new PrefetchBackoff();
        DateTimeOffset now = Start;
        Assert.Empty(backoff.Blocked(now));
        Assert.Null(backoff.NextRetry(now));

        foreach (TimeSpan delay in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1) })
        {
            backoff.Failed(Message, now);
            Assert.Equal([Message], backoff.Blocked(now + delay - TimeSpan.FromTicks(1)));
            Assert.Equal(now + delay, backoff.NextRetry(now));
            now += delay;
            Assert.Empty(backoff.Blocked(now));
        }

        backoff.Failed(Message, now);
        Assert.Equal([Message], backoff.Blocked(now + TimeSpan.FromDays(365)));
        Assert.Null(backoff.NextRetry(now));
    }

    [Fact]
    public void A_success_forgets_the_failures()
    {
        var backoff = new PrefetchBackoff();
        backoff.Failed(Message, Start);
        backoff.Failed(Message, Start + TimeSpan.FromMinutes(1));

        backoff.Succeeded(Message);
        Assert.Empty(backoff.Blocked(Start));

        backoff.Failed(Message, Start);
        Assert.Equal(Start + TimeSpan.FromMinutes(1), backoff.NextRetry(Start));
    }

    [Fact]
    public void The_next_retry_is_the_earliest_waiting_message()
    {
        var backoff = new PrefetchBackoff();
        backoff.Failed(new MessageId(1), Start);
        backoff.Failed(new MessageId(1), Start);
        backoff.Failed(new MessageId(2), Start + TimeSpan.FromMinutes(2));

        Assert.Equal(Start + TimeSpan.FromMinutes(3), backoff.NextRetry(Start + TimeSpan.FromMinutes(2)));
        Assert.Equal(Start + TimeSpan.FromMinutes(10), backoff.NextRetry(Start + TimeSpan.FromMinutes(3)));
    }
}
