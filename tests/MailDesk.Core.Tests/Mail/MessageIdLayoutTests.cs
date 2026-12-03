using MailDesk.Core.Mail;

namespace MailDesk.Core.Tests.Mail;

public sealed class MessageIdLayoutTests
{
    [Fact]
    public void First_id_of_a_second_is_the_second_shifted_by_20_bits()
    {
        long id = MessageIdLayout.Allocate(1_764_547_200_123, _ => null);

        Assert.Equal(1_764_547_200L << 20, id);
        Assert.Equal(1_764_547_200L, MessageIdLayout.SecondOfId(id));
        Assert.Equal(0, MessageIdLayout.SequenceOfId(id));
    }

    [Fact]
    public void Next_id_in_the_same_second_is_the_largest_used_plus_one()
    {
        long second = 1000;
        long used = MessageIdLayout.FirstIdOf(second) + 41;

        Assert.Equal(used + 1, MessageIdLayout.Allocate((second * 1000) + 999, s => s == second ? used : null));
    }

    [Fact]
    public void Exhausted_second_moves_to_the_next_second()
    {
        long second = 1000;
        long next = MessageIdLayout.Allocate(second * 1000, s => s == second ? MessageIdLayout.LastIdOf(second) : null);

        Assert.Equal(MessageIdLayout.FirstIdOf(second + 1), next);
    }

    [Fact]
    public void Exhausted_second_continues_after_the_ids_already_used_in_the_next_second()
    {
        long second = 1000;
        long next = MessageIdLayout.Allocate(
            second * 1000,
            s => s == second ? MessageIdLayout.LastIdOf(second) : s == second + 1 ? MessageIdLayout.FirstIdOf(second + 1) + 5 : null);

        Assert.Equal(MessageIdLayout.FirstIdOf(second + 1) + 6, next);
    }

    [Theory]
    [InlineData(-1L, 0L)]
    [InlineData(long.MinValue, 0L)]
    [InlineData(999L, 0L)]
    [InlineData(1000L, 1L)]
    [InlineData(long.MaxValue, MessageIdLayout.MaxSecond)]
    [InlineData((MessageIdLayout.MaxSecond * 1000) + 999, MessageIdLayout.MaxSecond)]
    [InlineData((MessageIdLayout.MaxSecond + 1) * 1000, MessageIdLayout.MaxSecond)]
    public void Negative_and_too_large_times_are_clamped(long unixMilliseconds, long second)
    {
        Assert.Equal(second, MessageIdLayout.SecondOf(unixMilliseconds));
    }

    [Fact]
    public void Largest_possible_id_fits_in_53_bits()
    {
        Assert.Equal((1L << 53) - 1, MessageIdLayout.LastIdOf(MessageIdLayout.MaxSecond));
    }

    [Fact]
    public void Running_out_of_every_id_after_the_received_time_is_an_error()
    {
        Assert.Throws<InvalidOperationException>(() => MessageIdLayout.Allocate(long.MaxValue, s => MessageIdLayout.LastIdOf(s)));
    }

    [Fact]
    public void Ids_increase_with_the_received_time()
    {
        var used = new Dictionary<long, long>();
        long previous = -1;
        foreach (long ms in new long[] { 5_000, 5_000, 5_999, 6_000, 6_500, 120_000 })
        {
            long id = MessageIdLayout.Allocate(ms, s => used.TryGetValue(s, out long largest) ? largest : null);
            used[MessageIdLayout.SecondOfId(id)] = id;
            Assert.True(id > previous, $"id {id} for {ms} ms is not larger than {previous}");
            previous = id;
        }
    }
}
