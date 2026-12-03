using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Tests.Storage;

public sealed class ChangeSetTests
{
    private static readonly AccountId Account = new(1);

    [Fact]
    public void A_new_builder_is_empty()
    {
        Assert.True(new ChangeSetBuilder().IsEmpty);
    }

    [Fact]
    public void Structure_change_is_not_downgraded_by_a_later_count_change()
    {
        var builder = new ChangeSetBuilder();

        builder.FolderChanged(new FolderId(5), Account, FolderChangeKind.Structure);
        builder.FolderChanged(new FolderId(5), Account, FolderChangeKind.Counts);

        Assert.Equal(FolderChangeKind.Structure, builder.Build(1, ChangeOrigin.Sync).Folders.Single().Kind);
    }

    [Fact]
    public void Count_change_is_upgraded_by_a_later_structure_change()
    {
        var builder = new ChangeSetBuilder();

        builder.FolderChanged(new FolderId(5), Account, FolderChangeKind.Counts);
        builder.FolderChanged(new FolderId(5), Account, FolderChangeKind.Structure);

        Assert.Equal(FolderChangeKind.Structure, builder.Build(1, ChangeOrigin.Sync).Folders.Single().Kind);
    }

    [Fact]
    public void Thread_recorded_twice_keeps_the_first_before_and_the_last_after()
    {
        var builder = new ChangeSetBuilder();
        var thread = new ThreadId(7);

        builder.ThreadChanged(thread, Account, Set(1), Set(2));
        builder.ThreadChanged(thread, Account, Set(2), Set(3));

        ThreadChange change = builder.Build(1, ChangeOrigin.LocalAction).Threads.Single();
        Assert.Equal(Set(1), change.Before);
        Assert.Equal(Set(3), change.After);
    }

    [Fact]
    public void Build_carries_the_sequence_origin_and_every_recorded_entity_once()
    {
        var builder = new ChangeSetBuilder();
        builder.AccountChanged(Account);
        builder.AccountChanged(Account);
        builder.MessageChanged(new MessageId(10), new ThreadId(7), Account);
        builder.MessageChanged(new MessageId(10), new ThreadId(7), Account);

        ChangeSet set = builder.Build(42, ChangeOrigin.Maintenance);

        Assert.False(builder.IsEmpty);
        Assert.Equal(42, set.Sequence);
        Assert.Equal(ChangeOrigin.Maintenance, set.Origin);
        Assert.Single(set.Accounts);
        Assert.Single(set.Messages);
        Assert.Empty(set.Folders);
        Assert.Empty(set.Threads);
    }

    private static HashSet<FolderId> Set(params long[] ids) => [.. ids.Select(id => new FolderId(id))];
}
