using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage;

/// <summary>把以郵件資料庫為來源的全部儲存元件與讀取介面註冊進相依注入容器。</summary>
public static class MailboxStorageServiceCollectionExtensions
{
    /// <summary>
    /// 註冊儲存核心、郵件儲存、全文索引、收件者歷史、內容檔案區與它的參照來源、清單即時查詢、資料夾窗格、討論串內容，
    /// 以及背景維護（登錄為主機服務）。資料庫與內容檔案區的位置取自容器中的 <see cref="ProfileLayout"/>。
    /// </summary>
    /// <remarks>
    /// 啟動流程必須在取用任何讀取介面或啟動主機之前，以 <see cref="MigrationRunner.Migrate"/> 把資料庫移轉到最新版本。
    /// </remarks>
    public static IServiceCollection AddMailboxStorage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);

        // 郵件儲存同時是寫入的服務與交易參與者，兩者必須是同一個實例，提交前才會重算它記下的郵件與討論串
        services.TryAddSingleton(provider => new MailStore(provider.GetRequiredService<TimeProvider>()));

        // 一個內容目錄只能由一個實例管理：它記得本次執行寫入過的內容，清理時才不會刪掉還沒提交參照的檔案
        services.TryAddSingleton(provider => new ContentStore(
            provider.GetRequiredService<ProfileLayout>().ContentDirectory,
            provider.GetRequiredService<ILogger<ContentStore>>()));

        // 交易參與者依註冊的順序呼叫：全文索引取用郵件儲存在交易中記錄的郵件，所以排在郵件儲存之後
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<MailStore>());
        // 閱讀、摘要與全文索引以同一個解碼器解碼內文，字元集的規則與日誌都一致
        services.TryAddSingleton(provider => new BodyTextDecoder(provider.GetRequiredService<ILogger<BodyTextDecoder>>()));
        services.AddSingleton<ITransactionParticipant>(provider => new SearchIndex(provider.GetRequiredService<ContentStore>(), provider.GetRequiredService<BodyTextDecoder>()));

        // 收件者歷史讀取郵件儲存重算後的草稿旗標與可見性，所以也排在郵件儲存之後
        services.AddSingleton<ITransactionParticipant>(_ => new RecipientHistoryRecorder());
        services.AddStorageCore();

        services.AddSingleton<IContentReferenceSource>(_ => new MessagePartContentSource());
        services.AddSingleton<IContentReferenceSource>(_ => new RawMessageContentSource());

        // 清單的世代編號以實例計算，所以只有一個；容器中有台灣繁體顯示時，主旨與摘要在背景查詢中轉換
        services.AddSingleton<IThreadListSource>(provider => new ThreadListSource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ThreadListSource>>(),
            displayConversion: provider.GetService<IDisplayConversion>()));
        services.AddSingleton<IMailboxDirectory>(provider => new StorageMailboxDirectory(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<StorageMailboxDirectory>>()));
        services.AddSingleton<IThreadReader>(provider => new StorageThreadReader(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<ILogger<StorageThreadReader>>(),
            provider.GetRequiredService<BodyTextDecoder>()));

        // 閱讀區的內文來源與討論串變化通知；放行的寄件者保存在設定檔，所以不隨郵件資料庫註冊
        services.AddSingleton<IMessageBodySource>(provider => new StorageBodySource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<ILogger<StorageBodySource>>()));
        services.AddSingleton<IThreadContentWatcher>(provider => new StorageThreadContentWatcher(provider.GetRequiredService<IChangeSetFeed>()));

        services.AddSingleton<IRecipientHistoryReader>(provider => new StorageRecipientHistoryReader(provider.GetRequiredService<IStorageReader>()));

        // 操作日誌：介面的入口、唯讀的讀取與背景維護的清除都在這裡取得
        services.AddMailOperations();

        services.TryAddSingleton(provider => new StorageMaintenance(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<OperationLog>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetServices<IContentReferenceSource>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<StorageMaintenance>>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<StorageMaintenance>());
        return services;
    }
}
