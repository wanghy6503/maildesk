using System.Threading.Channels;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 以桌面程式使用的註冊方法組合全部儲存元件，經由真正的寫入者執行一個郵件操作：
/// 提交之後清單與資料夾窗格在去抖動的時間內反映投影，而且討論串離開清單的原因是本機操作。
/// </summary>
public sealed class OperationCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();
    private readonly MovePlanner _planner = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task A_committed_operation_reaches_the_thread_list_and_the_folder_pane_as_a_local_action()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<IMailActionPlanner>(_planner);
        builder.Services.AddMailboxStorage();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        MailStore store = services.GetRequiredService<MailStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        IMailboxDirectory directory = services.GetRequiredService<IMailboxDirectory>();
        var directoryChanges = Channel.CreateUnbounded<bool>();
        directory.Changed += (_, _) => directoryChanges.Writer.TryWrite(true);

        (AccountId account, FolderId inbox, FolderId archive) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return (
                    id,
                    store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox),
                    store.UpsertCollection(t, id, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive));
            },
            Token);
        _planner.Source = inbox;
        _planner.Destination = archive;

        using IThreadListQuery query = services.GetRequiredService<IThreadListSource>().Open(new MailboxView(MailboxViewKind.UnifiedInbox));
        var listChanges = Channel.CreateUnbounded<ThreadListChange>();
        query.Changed += (_, change) => listChanges.Writer.TryWrite(change);
        Assert.Empty((await query.LoadMoreAsync(50, Token)).Items);

        StoredMessage stored = await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                StoredMessage message = store.WriteMessage(t, account, TestMail.Message("<hello@test>", subject: "Hello"));
                store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.Seen);
                return message;
            },
            Token);
        ThreadListChange arrived = await listChanges.Reader.ReadAsync(Token).AsTask().WaitAsync(StorageScratch.Timeout, Token);
        Assert.Equal(stored.Thread, Assert.Single(arrived.Added).Id);
        await WaitForAsync(directory, directoryChanges, snapshot => Counts(snapshot, inbox).Total == 1);

        OperationOutcome outcome = await services.GetRequiredService<IMailOperations>()
            .PerformAsync(new MailAction(MailActionKind.Archive), new MailboxView(MailboxViewKind.UnifiedInbox), [stored.Thread], OperationSource.User, Token);

        Assert.NotNull(outcome.Batch);
        Assert.True(outcome.CanUndo);
        Assert.Equal([stored.Thread], outcome.Changed);

        ThreadListChange left = await listChanges.Reader.ReadAsync(Token).AsTask().WaitAsync(StorageScratch.Timeout, Token);
        ThreadRemoval removal = Assert.Single(left.Removed);
        Assert.Equal(stored.Thread, removal.Thread);
        Assert.Equal(RemovalReason.LocalAction, removal.Reason);

        MailboxDirectory moved = await WaitForAsync(directory, directoryChanges, snapshot => Counts(snapshot, archive).Total == 1);
        Assert.Equal(new FolderCounts(0, 0), Counts(moved, inbox));
        Assert.Equal(new FolderCounts(0, 1), Counts(moved, archive));

        Assert.Equal(1, await services.GetRequiredService<IOperationReader>().CountUnfinishedAsync(account, Token));
        await host.StopAsync(Token);
    }

    private static FolderCounts Counts(MailboxDirectory snapshot, FolderId folder) =>
        snapshot.Accounts.SelectMany(a => a.Folders).FirstOrDefault(f => f.Id == folder)?.Counts ?? default;

    private static async Task<MailboxDirectory> WaitForAsync(IMailboxDirectory directory, Channel<bool> notifications, Func<MailboxDirectory, bool> condition)
    {
        while (true)
        {
            await notifications.Reader.ReadAsync(Token).AsTask().WaitAsync(StorageScratch.Timeout, Token);
            MailboxDirectory snapshot = await directory.GetAsync(Token);
            if (condition(snapshot))
            {
                return snapshot;
            }
        }
    }

    /// <summary>把來源資料夾中每一份已確認副本搬到目的資料夾的策略；只用來驅動組合測試。</summary>
    private sealed class MovePlanner : IMailActionPlanner
    {
        public FolderId Source { get; set; }

        public FolderId Destination { get; set; }

        public OperationPlan Plan(MailAction action, MailboxView view, IReadOnlyList<ThreadFacts> threads, IReadOnlyDictionary<AccountId, AccountFacts> accounts)
        {
            var operations = new List<PlannedOperation>();
            var changed = new List<ThreadId>();
            var unchanged = new List<ThreadId>();
            foreach (ThreadFacts thread in threads)
            {
                OperationTarget[] targets =
                [
                    .. thread.Messages.SelectMany(message => message.Copies
                        .Where(copy => copy.Folder == Source && copy.Copy is ConfirmedCopy)
                        .Select(copy => new OperationTarget(message.Id, copy.Copy)))
                ];
                if (targets.Length == 0)
                {
                    unchanged.Add(thread.Id);
                    continue;
                }

                operations.Add(new PlannedOperation(thread.Account, Source, new MoveIntent(Destination), targets));
                changed.Add(thread.Id);
            }

            return new OperationPlan(operations, changed, unchanged, []);
        }
    }
}
