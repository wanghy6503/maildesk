using System.Threading.Channels;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Storage.Reading;

/// <summary>
/// 以桌面程式使用的註冊方法與同樣的主機組合全部儲存元件，在暫存的設定檔目錄中經由真正的寫入者寫入，
/// 確認清單查詢、資料夾窗格與討論串內容都讀到新的資料。
/// </summary>
public sealed class MailboxStorageCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Writes_through_the_registered_writer_reach_the_thread_list_the_folder_pane_and_the_thread_reader()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        // 郵件儲存是同一個實例，同時是服務與第一個交易參與者；全文索引與收件者歷史排在它之後
        MailStore store = services.GetRequiredService<MailStore>();
        ITransactionParticipant[] participants = [.. services.GetServices<ITransactionParticipant>()];
        Assert.Same(store, participants[0]);
        Assert.IsType<SearchIndex>(participants[1]);
        Assert.IsType<RecipientHistoryRecorder>(participants[2]);
        Assert.Equal(3, participants.Length);
        Assert.Same(services.GetRequiredService<StorageMaintenance>(), Assert.Single(services.GetServices<IHostedService>()));
        Assert.Same(services.GetRequiredService<IThreadListSource>(), services.GetRequiredService<IThreadListSource>());

        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        IMailboxDirectory directory = services.GetRequiredService<IMailboxDirectory>();
        var directoryChanges = Channel.CreateUnbounded<bool>();
        directory.Changed += (_, _) => directoryChanges.Writer.TryWrite(true);

        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            Token);
        MailboxDirectory withAccount = await WaitForAsync(directory, directoryChanges, snapshot => snapshot.Accounts.Count == 1);
        Assert.Equal(inbox, Assert.Single(withAccount.Accounts[0].Folders).Id);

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
                store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.None);
                return message;
            },
            Token);

        ThreadListChange change = await listChanges.Reader.ReadAsync(Token).AsTask().WaitAsync(StorageScratch.Timeout, Token);
        Assert.Equal(stored.Thread, Assert.Single(change.Added).Id);
        Assert.Equal("Hello", change.Added[0].Subject);

        MailboxDirectory withMail = await WaitForAsync(directory, directoryChanges, snapshot => snapshot.Accounts[0].Folders[0].Counts.Total == 1);
        Assert.Equal(new FolderCounts(1, 1), withMail.Accounts[0].Folders[0].Counts);
        Assert.Equal(new FolderCounts(1, 1), withMail.CrossAccountCounts[MailboxViewKind.UnifiedInbox]);

        ThreadContent? content = await services.GetRequiredService<IThreadReader>().GetThreadAsync(stored.Thread, Token);
        Assert.Equal(stored.Id, Assert.Single(Assert.IsType<ThreadContent>(content).Messages).Id);

        await host.StopAsync(Token);
    }

    /// <summary>等到資料夾窗格通知、而且讀到的快照符合條件為止；多次寫入可能合併成一次通知。</summary>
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
}
