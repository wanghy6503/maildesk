using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static MailDesk.Infrastructure.Tests.Storage.Recipients.RecipientFixture;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>
/// 以桌面程式使用的註冊方法組成儲存，經由真正的寫入者寫入郵件後，以註冊的排名查詢讀到同一個交易更新的收件者歷史。
/// </summary>
public sealed class RecipientHistoryCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Mail_written_through_the_registered_writer_updates_the_history_read_by_the_registered_reader()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        MailStore store = services.GetRequiredService<MailStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        AccountId account = await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount(Me, "Me", AccountProvider.Imap));
                FolderId inbox = store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                var incoming = new IncomingMessage
                {
                    MessageIdHeader = "<hello@example.net>",
                    Addresses = new MessageAddresses { From = [A("alice@example.com", "Alice")], To = [A(Me), A("bob@example.com")] },
                    ReceivedAt = MailFixture.Start,
                };
                StoredMessage message = store.WriteMessage(t, id, incoming);
                store.UpsertPlacement(t, message.Id, inbox, 1, 1, PlacementFlagSet.None);
                return id;
            },
            Token);

        IReadOnlyList<RankedRecipient> ranked = await services.GetRequiredService<IRecipientHistoryReader>().FindAsync(account, "al", 10, Token);

        Assert.Equal(new RankedRecipient("alice@example.com", "Alice", 0, 1, MailFixture.Start), Assert.Single(ranked));
    }
}
