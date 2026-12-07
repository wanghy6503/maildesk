using MailDesk.Core.Content;
using MailDesk.Core.Conversion;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Export;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>把本機封存、原始郵件的匯出與上傳註冊進相依注入容器。</summary>
public static class LocalArchiveServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ILocalArchive"/>（匯入與資料夾、帳號名稱的管理）、<see cref="IMessageExport"/>（EML 與 mboxrd 的匯出）、
    /// 郵件檔的檢視需要的 <see cref="IMessageFiles"/>、
    /// 本機封存不可回收的 <see cref="IContentReferenceSource"/>、備份計入的 <see cref="ILocalArchiveMessageCounter"/>、<see cref="IArchiveUpload"/> 與登錄為寄出類工作來源的
    /// <see cref="ArchiveUploadWorkSource"/>，並讓 <see cref="IOperationActivity"/> 的活動明細加上上傳的列。
    /// </summary>
    /// <remarks>
    /// 必須在郵件儲存（<c>AddMailboxStorage</c>，含郵件操作與它的 <see cref="IOperationActivity"/>）與內容下載（<c>AddContentDownloads</c>）
    /// 之後呼叫；同步（<c>AddMailSync</c>）在建立執行者時才取得寄出類工作的來源與內容參照的來源，順序不拘。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有 <see cref="IOperationActivity"/>。</exception>
    public static IServiceCollection AddLocalArchive(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IArchiveUpload)))
        {
            // 已經註冊過：活動明細只包裝一次
            return services;
        }

        ServiceDescriptor activity = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IOperationActivity))
            ?? throw new InvalidOperationException("Register the mailbox storage before the local archive: the upload activity extends the operation activity.");

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILocalArchive>(provider => new LocalArchiveService(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<ILogger<LocalArchiveService>>()));
        services.TryAddSingleton<IMessageExport>(provider => new MessageExport(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IMessageContentService>(),
            provider.GetRequiredService<ILogger<MessageExport>>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContentReferenceSource, LocalArchiveContentSource>());
        services.TryAddSingleton<ILocalArchiveMessageCounter, LocalArchiveMessageCounter>();
        services.TryAddSingleton<IMessageFiles>(provider => new MessageFiles(
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<IRemoteImageFetcher>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>(),
            provider.GetService<IChineseConverter>(),
            provider.GetService<IDisplayConversion>()));

        services.TryAddSingleton(provider => new ArchiveUploadStore(provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(provider => new ArchiveUploadWorkSource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ArchiveUploadStore>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboundWorkSource, ArchiveUploadWorkSource>(provider => provider.GetRequiredService<ArchiveUploadWorkSource>()));
        services.TryAddSingleton<IArchiveUpload>(provider => new ArchiveUploadService(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ArchiveUploadStore>(),
            provider.GetRequiredService<ArchiveUploadWorkSource>(),
            provider.GetRequiredService<ILogger<ArchiveUploadService>>()));

        // 活動明細：原本的操作日誌活動被包在上傳的活動裡，由它一併釋放
        services.Remove(activity);
        services.AddSingleton<IOperationActivity>(provider => new ArchiveUploadActivity(
            Create(provider, activity),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ArchiveUploadStore>(),
            provider.GetRequiredService<ArchiveUploadWorkSource>()));

        return services;
    }

    /// <summary>依原本的註冊建立被包裝的活動。</summary>
    private static IOperationActivity Create(IServiceProvider provider, ServiceDescriptor descriptor) =>
        (IOperationActivity)(descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!));
}
