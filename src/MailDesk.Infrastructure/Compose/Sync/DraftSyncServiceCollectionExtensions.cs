using System.Security.Cryptography;
using MailDesk.Core.Content;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose.Sync;

/// <summary>把草稿與伺服器的同步註冊進相依注入容器。</summary>
public static class DraftSyncServiceCollectionExtensions
{
    /// <summary>
    /// 註冊草稿同步（<see cref="DraftSyncWorkSource"/>，登錄為寄出類工作的來源 <see cref="IOutboundWorkSource"/>）：
    /// 每個帳號的同步執行者啟動時建立自己的草稿同步工作。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、草稿（<c>AddCompose</c>）、MIME 組裝（<c>AddMessageAssembly</c>）、
    /// 內容的下載（<c>AddContentDownloads</c>）與同步（<c>AddMailSync</c>，它在建立執行者時取得所有寄出類工作的來源）。
    /// 有寄送（<c>AddSending</c>）時，寄送成功之後立即刪除草稿在伺服器上的副本；沒有時等下一次同步。
    /// </remarks>
    public static IServiceCollection AddDraftSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new DraftSyncWorkSource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<IMessageAssembler>(),
            provider.GetRequiredService<IMessageBodySource>(),

            // 下載服務經由同步的監督者執行，監督者又在建立執行者時取得這個來源：延到第一次使用時才取得，兩者才不互相依賴
            () => provider.GetRequiredService<IMessageContentService>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>(),
            RandomNumberGenerator.Fill,
            provider.GetService<SubmissionChangeNotifier>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboundWorkSource, DraftSyncWorkSource>(provider => provider.GetRequiredService<DraftSyncWorkSource>()));
        return services;
    }
}
