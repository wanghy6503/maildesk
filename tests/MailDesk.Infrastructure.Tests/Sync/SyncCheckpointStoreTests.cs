using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>同步檢查點的讀寫、規劃需要的本機事實，以及世代重設的副本移除。</summary>
public sealed class SyncCheckpointStoreTests : IDisposable
{
    private readonly MailFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_folder_without_a_checkpoint_reads_as_none_with_no_local_facts()
    {
        (_, FolderId inbox) = await SetUpAsync();
        var store = new SyncCheckpointStore(_fixture.Storage);

        (SyncCheckpoint? checkpoint, LocalFolderFacts facts) = await store.ReadForPlanningAsync(inbox, Token);

        Assert.Null(checkpoint);
        Assert.Equal(0, facts.CopyCount);
        Assert.Null(facts.HighestUid);
        Assert.Empty(facts.NewestUids);
    }

    [Fact]
    public async Task A_written_checkpoint_reads_back_with_every_field_and_is_replaced_by_the_next_write()
    {
        (_, FolderId inbox) = await SetUpAsync();
        var store = new SyncCheckpointStore(_fixture.Storage);
        var first = new SyncCheckpoint(7, 100, 100, 55, null);
        var second = new SyncCheckpoint(7, 120, 1, (ulong)long.MaxValue, MailFixture.Start);

        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, inbox, first));
        Assert.Equal(first, await store.ReadAsync(inbox, Token));

        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, inbox, second));
        Assert.Equal(second, await store.ReadAsync(inbox, Token));
        Assert.Equal(second, await _fixture.WriteAsync(t => SyncCheckpointStore.Read(t, inbox)));
        Assert.Equal(1, _fixture.Scalar<long>("SELECT count(*) FROM folder_sync"));
    }

    [Fact]
    public async Task Local_facts_count_only_copies_of_the_checkpoint_generation_in_the_synced_range_and_list_the_newest_four_hundred()
    {
        (AccountId account, FolderId inbox) = await SetUpAsync();
        await _fixture.WriteAsync(t =>
        {
            // 已同步範圍 [10, 600) 中的 450 個副本，範圍之上一個抓取途中斷線留下的副本，以及另一個世代的副本
            for (int uid = 10; uid < 460; uid++)
            {
                Deliver(t, account, inbox, 7, uid);
            }

            Deliver(t, account, inbox, 7, 700);
            Deliver(t, account, inbox, 6, 900);
            SyncCheckpointStore.Write(t, inbox, new SyncCheckpoint(7, 600, 10, null, null));
        });
        var store = new SyncCheckpointStore(_fixture.Storage);

        (SyncCheckpoint? checkpoint, LocalFolderFacts facts) = await store.ReadForPlanningAsync(inbox, Token);

        Assert.Equal(new SyncCheckpoint(7, 600, 10, null, null), checkpoint);
        Assert.Equal(450, facts.CopyCount);
        Assert.Equal(700u, facts.HighestUid);
        Assert.Equal(Enumerable.Range(60, 400).Select(uid => (uint)uid).Reverse(), facts.NewestUids);
        Assert.Equal(Enumerable.Range(10, 11).Select(uid => (uint)uid), (await store.ReadLocalUidsAsync(inbox, 7, new UidRange(1, 20), Token)).Order());
        Assert.Equal(450, await store.CountLocalAsync(inbox, 7, new UidRange(1, 600), Token));
        Assert.Equal(1, await store.CountLocalAsync(inbox, 6, new UidRange(1, 1000), Token));

        // 規劃器接受這份事實
        FolderRound round = SyncPlanner.StartRound(new FolderRoundInput
        {
            Checkpoint = checkpoint,
            Server = new FolderServerState(7, 600, false, null, 450, 0),
            Capabilities = new ServerCapabilities(),
            Pass = SyncPass.Full,
            Memory = FolderScanMemory.AfterStart(MailFixture.Start),
            LocalCopyCount = facts.CopyCount,
            NewestLocalUids = facts.NewestUids,
            HighestLocalUid = facts.HighestUid,
            Now = MailFixture.Start,
        });
        Assert.NotNull(round.Current);
    }

    [Fact]
    public async Task A_generation_reset_removes_copies_of_other_generations_or_every_copy_and_orphans_their_messages()
    {
        (AccountId account, FolderId inbox) = await SetUpAsync();
        await _fixture.WriteAsync(t =>
        {
            Deliver(t, account, inbox, 6, 1);
            Deliver(t, account, inbox, 7, 2);
            Deliver(t, account, inbox, 7, 3);
        });

        int outside = await _fixture.WriteAsync(t => new FolderSyncWriter(_fixture.Store, account, inbox, 7, null).RemoveForGenerationReset(t, removeAll: false));
        Assert.Equal(1, outside);
        Assert.Equal([2L, 3L], _fixture.Query<long>("SELECT uid FROM placement ORDER BY uid"));

        int all = await _fixture.WriteAsync(t => new FolderSyncWriter(_fixture.Store, account, inbox, 7, null).RemoveForGenerationReset(t, removeAll: true));
        Assert.Equal(2, all);
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM placement"));
        Assert.Equal(3, _fixture.Scalar<long>("SELECT count(*) FROM message WHERE orphaned_at IS NOT NULL"));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Deleting_the_folder_deletes_its_checkpoint()
    {
        (_, FolderId inbox) = await SetUpAsync();
        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, inbox, new SyncCheckpoint(7, 1, 1, null, null)));

        await _fixture.WriteAsync(t => _fixture.Store.DeleteCollection(t, inbox));

        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM folder_sync"));
    }

    private void Deliver(IWriteTransaction t, AccountId account, FolderId folder, long uidValidity, long uid)
    {
        StoredMessage stored = _fixture.Store.WriteMessage(t, account, TestMail.Message($"<m{uidValidity}-{uid}@example.com>", subject: $"m {uid}"));
        _fixture.Store.UpsertPlacement(t, stored.Id, folder, uidValidity, uid, PlacementFlagSet.None);
    }

    private async Task<(AccountId Account, FolderId Inbox)> SetUpAsync()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        return (account, inbox);
    }
}
