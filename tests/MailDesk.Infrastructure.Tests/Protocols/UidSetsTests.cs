using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class UidSetsTests
{
    public static TheoryData<uint[], string> Compressions => new()
    {
        { [], "" },
        { [7], "7" },
        { [1, 2, 3], "1:3" },
        { [3, 1, 2], "1:3" },
        { [1, 2, 3, 3, 2], "1:3" },
        { [1, 3, 5], "1,3,5" },
        { [9, 10, 11, 12, 1, 2, 3, 4, 5, 7], "1:5,7,9:12" },
        { [4294967294, 1], "1,4294967294" },
    };

    [Theory]
    [MemberData(nameof(Compressions))]
    public void Uids_compress_into_sorted_non_adjacent_ranges_with_explicit_bounds(uint[] uids, string expected)
    {
        IReadOnlyList<UidRange> ranges = UidSets.Compress(uids);

        Assert.Equal(expected, UidSets.Format(ranges));
        Assert.DoesNotContain('*', UidSets.Format(ranges));
    }

    [Fact]
    public void Uid_zero_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => UidSets.Compress([0, 1]));
    }

    [Fact]
    public void A_set_that_fits_stays_in_one_chunk()
    {
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress([1, 2, 3, 10]), 100, null);

        IReadOnlyList<UidRange> chunk = Assert.Single(chunks);
        Assert.Equal("1:3,10", UidSets.Format(chunk));
    }

    [Fact]
    public void Chunks_respect_the_length_limit_including_separators()
    {
        // 第一段「1,3,5,7,9,11,13,15,17,19」是 24 個字元，再加「,21」就超過 25
        uint[] odd = [.. Enumerable.Range(0, 30).Select(i => (uint)((2 * i) + 1))];

        IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress(odd), 25, null);

        Assert.All(chunks, chunk => Assert.True(UidSets.Format(chunk).Length <= 25, UidSets.Format(chunk)));
        Assert.Equal(odd, chunks.SelectMany(c => c).Select(r => r.First));
        Assert.Equal("1,3,5,7,9,11,13,15,17,19", UidSets.Format(chunks[0]));
    }

    [Fact]
    public void Chunks_respect_the_message_limit_by_cutting_ranges()
    {
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress([.. Range(1, 25), 30, 31, 40]), 1000, 10);

        Assert.Equal(["1:10", "11:20", "21:25,30:31,40"], chunks.Select(UidSets.Format));
    }

    [Fact]
    public void Randomized_sets_split_into_chunks_that_reassemble_exactly_and_respect_both_limits()
    {
        const int seed = 20261203;
        var random = new Random(seed);
        for (int round = 0; round < 200; round++)
        {
            int count = random.Next(0, 3000);
            uint[] uids = [.. Enumerable.Range(0, count).Select(_ => (uint)random.Next(1, 20000))];
            int maxLength = random.Next(21, 400);
            uint? maxUids = random.Next(2) == 0 ? null : (uint)random.Next(1, 500);

            IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress(uids), maxLength, maxUids);

            string context = $"seed {seed}, round {round}, {count} UIDs, length {maxLength}, limit {maxUids}";
            uint[] reassembled = [.. chunks.SelectMany(c => c).SelectMany(r => Range(r.First, r.Last))];
            Assert.True(uids.Distinct().Order().SequenceEqual(reassembled), context);
            Assert.All(chunks, chunk =>
            {
                Assert.NotEmpty(chunk);
                Assert.True(UidSets.Format(chunk).Length <= maxLength, context);
                Assert.True(maxUids is null || chunk.Sum(r => (long)r.Count) <= maxUids, context);
            });
        }
    }

    [Fact]
    public void A_command_sized_split_keeps_each_set_under_the_command_budget()
    {
        uint[] uids = [.. Enumerable.Range(0, 5000).Select(i => (uint)((2 * i) + 100_001))];

        IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress(uids), UidSets.MaxSetLength, null);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(UidSets.Format(chunk).Length <= UidSets.MaxSetLength));
    }

    private static IEnumerable<uint> Range(uint first, uint last)
    {
        for (uint uid = first; uid <= last; uid++)
        {
            yield return uid;
        }
    }
}
