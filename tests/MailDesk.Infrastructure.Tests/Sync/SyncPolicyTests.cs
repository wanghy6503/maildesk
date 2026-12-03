using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>交易大小的調整、帳號與資料夾的退避，以及監督者重新啟動的間隔。</summary>
public sealed class SyncPolicyTests
{
    [Fact]
    public void The_first_batch_has_fifty_messages()
    {
        Assert.Equal(50, new TransactionSizer().Next);
    }

    [Theory]
    [InlineData(50, 50, 50)]
    [InlineData(50, 100, 25)]
    [InlineData(50, 25, 100)]
    [InlineData(40, 30, 67)]
    [InlineData(50, 1000, 5)]
    [InlineData(5, 400, 5)]
    [InlineData(50, 5, 200)]
    [InlineData(200, 10, 200)]
    public void The_next_batch_scales_the_previous_count_to_fifty_milliseconds_within_five_and_two_hundred(int previousCount, int elapsedMilliseconds, int expected)
    {
        Assert.Equal(expected, TransactionSizer.Compute(previousCount, TimeSpan.FromMilliseconds(elapsedMilliseconds)));
    }

    [Fact]
    public void A_batch_measured_as_taking_no_time_allows_the_largest_batch()
    {
        Assert.Equal(TransactionSizer.MaximumBatch, TransactionSizer.Compute(50, TimeSpan.Zero));
    }

    [Fact]
    public void Recording_a_batch_sets_the_size_of_the_next_one()
    {
        var sizer = new TransactionSizer();
        sizer.Record(50, TimeSpan.FromMilliseconds(160));
        Assert.Equal(16, sizer.Next);
        sizer.Record(16, TimeSpan.FromMilliseconds(16));
        Assert.Equal(50, sizer.Next);
    }

    [Fact]
    public void The_sizer_rejects_an_empty_batch_or_a_negative_time()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TransactionSizer.Compute(0, TimeSpan.FromMilliseconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => TransactionSizer.Compute(1, TimeSpan.FromMilliseconds(-1)));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 300)]
    [InlineData(50, 300)]
    public void Account_backoff_doubles_from_five_seconds_up_to_five_minutes(int failures, int ceilingSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(ceilingSeconds / 2.0), SyncBackoff.Account(failures, random: 0));
        Assert.Equal(TimeSpan.FromSeconds(ceilingSeconds * 0.75), SyncBackoff.Account(failures, random: 0.5));
    }

    [Fact]
    public void Account_backoff_is_scaled_by_a_random_factor_between_one_half_and_one()
    {
        // 固定種子：失敗時印出種子與次數即可重現
        const int seed = 20261203;
        var random = new Random(seed);
        for (int attempt = 0; attempt < 1000; attempt++)
        {
            int failures = random.Next(1, 12);
            TimeSpan ceiling = TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, failures - 1)));
            TimeSpan delay = SyncBackoff.Account(failures, random.NextDouble());
            Assert.True(delay >= ceiling / 2 && delay <= ceiling, $"seed {seed}, attempt {attempt}: {failures} failure(s) gave {delay}");
        }
    }

    [Fact]
    public void Account_backoff_rejects_a_random_factor_outside_zero_to_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncBackoff.Account(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncBackoff.Account(1, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncBackoff.Account(0, 0.5));
    }

    [Fact]
    public void Folder_backoff_waits_five_minutes_thirty_minutes_two_hours_and_then_every_six_hours()
    {
        Assert.Equal(
            [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(6), TimeSpan.FromHours(6)],
            Enumerable.Range(1, 6).Select(SyncBackoff.Folder));
    }

    [Fact]
    public void The_supervisor_restarts_a_crashed_actor_after_one_five_and_thirty_minutes_and_then_every_thirty_minutes()
    {
        Assert.Equal(
            [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30)],
            Enumerable.Range(1, 5).Select(SyncBackoff.Restart));
    }
}
