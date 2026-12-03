using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Downloads;

/// <summary>
/// 以註冊方法與主機組合內容的下載：按需的服務與預抓共用同一個下載器，預抓登錄為主機服務，下載經由監督者；
/// 帳號沒有在執行的同步執行者時，請求的結果是帳號沒有在同步，不會建立任何連線。
/// </summary>
public sealed class ContentDownloadCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_services_download_through_the_supervisor()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddMailboxStorage();
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        builder.Services.AddContentDownloads();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        MessageContentDownloader downloader = services.GetRequiredService<MessageContentDownloader>();
        Assert.Same(downloader, services.GetRequiredService<IMessageContentService>());
        Assert.IsType<SupervisorDownloadGateway>(services.GetRequiredService<IDownloadGateway>());
        Assert.Contains(services.GetServices<IHostedService>(), service => ReferenceEquals(service, services.GetRequiredService<ContentPrefetcher>()));
        Assert.Same(services.GetRequiredService<BodyTextDecoder>(), services.GetRequiredService<BodyTextDecoder>());

        MailStore store = services.GetRequiredService<MailStore>();
        MessageId message = await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                StoredMessage stored = store.WriteMessage(t, account, new IncomingMessage
                {
                    MessageIdHeader = "<composition@example.com>",
                    ReceivedAt = DateTimeOffset.UtcNow,
                    Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Size = 10 }],
                });
                store.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.None);
                return stored.Id;
            },
            Token);

        // 主機沒有啟動，帳號沒有同步執行者
        IReadOnlyList<MessageContentResult> results = await downloader.RequestBodiesAsync(new BodyRequest([message]), Token);

        Assert.Equal(ContentOutcome.AccountNotSyncing, Assert.Single(results).Outcome);
        SqliteConnection.ClearAllPools();
    }
}
