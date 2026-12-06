using System.Text;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 以註冊方法組合搜尋的簡繁通用：容器沒有循環的相依、正規化器取代預設的實作、變體索引排在全文索引之後、
/// 進度合併；以真正的寫入者寫入郵件時變體在同一個交易中寫入，主機的背景工作在功能關閉時清除變體。
/// </summary>
public sealed class SearchNormalizationCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_registered_services_write_variants_with_the_real_writer_and_clear_them_in_the_background()
    {
        var converter = new FakeChineseConverter();
        using IHost host = Build(services =>
        {
            services.AddSingleton<IChineseConverter>(converter);
            services.AddDisplayConversion();
            services.AddSearchTextNormalization();
            services.AddSearchTextNormalization();
        });
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        // 寫入者建立時取得所有交易參與者；正規化器依賴的顯示設定又依賴寫入者，容器中不得有循環
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        ChineseSearchTextNormalizer normalizer = services.GetRequiredService<ChineseSearchTextNormalizer>();
        Assert.Same(normalizer, services.GetRequiredService<ISearchTextNormalizer>());
        Assert.Same(services.GetRequiredService<SearchVariantBackfill>(), services.GetRequiredService<ISearchIndexStatus>());
        ITransactionParticipant[] participants = [.. services.GetServices<ITransactionParticipant>()];
        Assert.Single(participants, participant => participant is SearchVariantIndex);
        Assert.True(Array.FindIndex(participants, p => p is SearchIndex) < Array.FindIndex(participants, p => p is SearchVariantIndex));
        Assert.Single(services.GetServices<IHostedService>(), service => service is SearchVariantBackfill);

        IDisplayConversion display = services.GetRequiredService<IDisplayConversion>();
        display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        MessageId message = await DeliverAsync(services, writer, "软件更新通知", "请下载新的软件版本");

        Assert.Equal(normalizer.VariantsVersion, await VariantsVersionAsync(services, message));

        // 主機的背景工作在狀態改變時執行：關閉之後清除變體
        await host.StartAsync(Token);
        display.SetGlobalMode(ChineseConversionMode.Off);
        await WaitUntilAsync(async () => await VariantsVersionAsync(services, message) is null);
        await host.StopAsync(Token);
        Assert.Equal(0L, await services.GetRequiredService<IStorageReader>().ReadAsync((c, t) => Count(c, t, "SELECT count(*) FROM search_variant_unigram"), Token));
    }

    [Fact]
    public void The_normalizer_replaces_the_default_whichever_is_registered_first_and_the_index_progress_is_merged()
    {
        using IHost host = Build(services =>
        {
            services.AddSingleton<IChineseConverter>(new FakeChineseConverter());
            services.AddDisplayConversion();
            services.AddSearchTextNormalization();
            services.AddSearchIndexBackfill();
            services.AddLocalSearch();
        });
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        Assert.IsType<ChineseSearchTextNormalizer>(services.GetRequiredService<ISearchTextNormalizer>());
        Assert.IsType<SearchVariantBackfill>(services.GetRequiredService<ISearchIndexStatus>());
        Assert.NotNull(services.GetRequiredService<IStorageWriter>());
    }

    private static async Task<MessageId> DeliverAsync(IServiceProvider services, IStorageWriter writer, string subject, string body)
    {
        MailStore store = services.GetRequiredService<MailStore>();
        StoredContent content = await services.GetRequiredService<ContentStore>().WriteAsync(Encoding.UTF8.GetBytes(body), Token);
        AccountId account = await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap)), Token);
        return await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                StoredMessage stored = store.WriteMessage(t, account, new IncomingMessage
                {
                    MessageIdHeader = "<composed@example.com>",
                    Subject = subject,
                    Addresses = new MessageAddresses { From = [new EmailAddress(null, "sender@example.com")] },
                    Date = DateTimeOffset.UnixEpoch,
                    ReceivedAt = DateTimeOffset.UnixEpoch,
                    Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }],
                });
                store.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.Seen);
                store.WritePartContent(t, stored.Id, "1", content.Hash.Value, content.Length);
                return stored.Id;
            },
            Token);
    }

    private static Task<string?> VariantsVersionAsync(IServiceProvider services, MessageId message) =>
        services.GetRequiredService<IStorageReader>().ReadAsync(
            (connection, transaction) =>
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT variants_version FROM search_document WHERE message_id = @id";
                command.Parameters.AddWithValue("@id", message.Value);
                return command.ExecuteScalar() as string;
            },
            Token);

    private static long Count(Microsoft.Data.Sqlite.SqliteConnection connection, Microsoft.Data.Sqlite.SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        // 背景工作在另一條執行緒上進行；以短暫的輪詢等待它完成，失敗的上限是儲存測試共用的逾時
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(20, Token);
        }
    }

    private IHost Build(Action<IServiceCollection> register)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISettingsStore>(new MemorySettingsStore());
        builder.Services.AddMailboxStorage();
        register(builder.Services);
        return builder.Build();
    }
}
