using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync;

public sealed class SyncContractsTests
{
    [Theory]
    [InlineData(1u, 1u, 1u, "1")]
    [InlineData(1u, 1024u, 1024u, "1:1024")]
    [InlineData(4294967294u, 4294967295u, 2u, "4294967294:4294967295")]
    public void A_uid_range_has_explicit_bounds_and_is_written_as_an_imap_sequence_set(uint first, uint last, uint count, string text)
    {
        var range = new UidRange(first, last);

        Assert.Equal(count, range.Count);
        Assert.Equal(text, range.ToString());
        Assert.True(range.Contains(first));
        Assert.True(range.Contains(last));
        Assert.False(range.Contains(first - 1));
    }

    [Fact]
    public void A_uid_range_covering_every_uid_counts_without_overflow()
    {
        Assert.Equal(uint.MaxValue, new UidRange(1, uint.MaxValue).Count);
    }

    [Theory]
    [InlineData(0u, 5u)]
    [InlineData(6u, 5u)]
    public void A_uid_range_rejects_uid_zero_and_reversed_bounds(uint first, uint last)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UidRange(first, last));
    }

    [Fact]
    public void An_uninitialised_uid_range_cannot_be_used()
    {
        UidRange range = default;

        Assert.Throws<InvalidOperationException>(() => range.First);
        Assert.Throws<InvalidOperationException>(() => range.Count);
        Assert.Equal(string.Empty, range.ToString());
    }

    [Fact]
    public void A_folder_state_from_status_may_lack_uidnext_but_one_from_opening_the_folder_carries_an_estimate()
    {
        var fromStatus = new FolderServerState(uidValidity: 7, uidNext: null, uidNextEstimated: false, highestModSeq: null, count: 3, unseen: 1);
        var opened = new FolderServerState(uidValidity: 7, uidNext: 43, uidNextEstimated: true, highestModSeq: null, count: 3, unseen: null);

        Assert.Null(fromStatus.UidNext);
        Assert.Equal(1, fromStatus.Unseen);
        Assert.Equal(43u, opened.UidNext);
        Assert.True(opened.UidNextEstimated);
    }

    public static TheoryData<string, Func<FolderServerState>> InvalidFolderStates => new()
    {
        { "uidvalidity 0", () => new FolderServerState(0, 1, false, null, 0, null) },
        { "uidnext 0 instead of null", () => new FolderServerState(1, 0, false, null, 0, null) },
        { "estimate without a value", () => new FolderServerState(1, null, true, null, 0, null) },
        { "modseq 0 instead of null", () => new FolderServerState(1, 1, false, 0, 0, null) },
        { "negative count", () => new FolderServerState(1, 1, false, null, -1, null) },
        { "negative unseen", () => new FolderServerState(1, 1, false, null, 0, -1) },
    };

    [Theory]
    [MemberData(nameof(InvalidFolderStates))]
    public void A_folder_state_rejects_values_the_planner_must_not_see(string reason, Func<FolderServerState> create)
    {
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.ThrowsAny<ArgumentException>(create);
    }

    [Fact]
    public void Capabilities_default_to_the_plain_imap_path_and_reject_a_zero_message_limit()
    {
        var plain = new ServerCapabilities();

        Assert.False(plain.CondStore || plain.QResync || plain.ESearch || plain.GmailExtensions);
        Assert.Null(plain.MessageLimit);
        Assert.Equal(1000u, new ServerCapabilities { MessageLimit = 1000 }.MessageLimit);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerCapabilities { MessageLimit = 0 });
    }

    [Fact]
    public void A_new_checkpoint_has_an_empty_synced_range_at_the_server_uidnext()
    {
        var checkpoint = new SyncCheckpoint(uidValidity: 9, uidNext: 501, syncedMinUid: 501, highestModSeq: null, verifiedAt: null);

        Assert.Null(checkpoint.SyncedRange);
        Assert.False(checkpoint.BackfillComplete);
    }

    [Fact]
    public void A_checkpoint_exposes_its_synced_range_and_whether_backfill_reached_uid_one()
    {
        var partial = new SyncCheckpoint(9, uidNext: 501, syncedMinUid: 250, highestModSeq: 77, verifiedAt: null);
        var complete = new SyncCheckpoint(9, uidNext: 501, syncedMinUid: 1, highestModSeq: 77, verifiedAt: DateTimeOffset.UnixEpoch);

        Assert.Equal(new UidRange(250, 500), partial.SyncedRange);
        Assert.False(partial.BackfillComplete);
        Assert.Equal(new UidRange(1, 500), complete.SyncedRange);
        Assert.True(complete.BackfillComplete);
    }

    [Theory]
    [InlineData(0u, 1u, 1u, null)]
    [InlineData(1u, 0u, 1u, null)]
    [InlineData(1u, 5u, 0u, null)]
    [InlineData(1u, 5u, 6u, null)]
    [InlineData(1u, 5u, 1u, 0ul)]
    [InlineData(1u, 5u, 1u, 9223372036854775808ul)]
    public void A_checkpoint_keeps_one_le_synced_min_le_uidnext_and_a_storable_modseq(uint uidValidity, uint uidNext, uint syncedMinUid, ulong? modSeq)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SyncCheckpoint(uidValidity, uidNext, syncedMinUid, modSeq, null));
    }
}
