using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.RemoteSearch;

/// <summary>
/// 以註冊方法與主機組合遠端搜尋：搜尋的清單帶有遠端搜尋（與註冊的呼叫順序無關），命令經由同步的監督者；
/// 帳號沒有在執行的同步執行者時，遠端的狀態是沒有在同步，不會建立任何連線。
/// </summary>
public sealed class RemoteSearchCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_search_list_searches_the_server_through_the_supervisor(bool remoteFirst)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddMailboxStorage();
        if (remoteFirst)
        {
            builder.Services.AddRemoteSearch();
        }

        builder.Services.AddLocalSearch();
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        builder.Services.AddContentDownloads();
        if (!remoteFirst)
        {
            builder.Services.AddRemoteSearch();
        }

        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        IRemoteSearchService remote = services.GetRequiredService<IRemoteSearchService>();
        Assert.IsType<RemoteSearchCoordinator>(remote);
        Assert.IsType<SupervisorRemoteSearchGateway>(services.GetRequiredService<IRemoteSearchGateway>());
        Assert.Same(remote, Assert.IsType<ThreadListSource>(services.GetRequiredService<IThreadListSource>()).RemoteSearch);

        MailStore store = services.GetRequiredService<MailStore>();
        AccountId account = await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                FolderId inbox = store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                SyncCheckpointStore.Write(t, inbox, new SyncCheckpoint(1, 1, 1, null, null));
                return id;
            },
            Token);

        // 主機沒有啟動，帳號沒有同步執行者
        using var query = (ISearchThreadListQuery)services.GetRequiredService<IThreadListSource>().Open(new MailboxView(MailboxViewKind.AllMail) { SearchText = "hello" });
        await query.LoadMoreAsync(10, Token);
        var reached = new TaskCompletionSource<SearchListStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        query.StatusChanged += (_, status) =>
        {
            if (status.Remote.Count > 0)
            {
                reached.TrySetResult(status);
            }
        };
        SearchListStatus status = query.Status.Remote.Count > 0 ? query.Status : await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Equal([new RemoteSearchStatus(account, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NotSyncing)], status.Remote);
        SqliteConnection.ClearAllPools();
    }
}
