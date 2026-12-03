using MailDesk.Core.Content;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>把郵件內容的下載註冊進相依注入容器。</summary>
public static class ContentDownloadServiceCollectionExtensions
{
    /// <summary>
    /// 註冊內容的下載（<see cref="MessageContentDownloader"/>，也是 <see cref="IMessageContentService"/>）、經由監督者的下載入口
    /// （<see cref="IDownloadGateway"/>，已註冊其他實作時保留它），以及背景預抓（<see cref="ContentPrefetcher"/>，登錄為主機服務）。
    /// </summary>
    /// <remarks>容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）與同步（<c>AddMailSync</c>）。</remarks>
    public static IServiceCollection AddContentDownloads(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new BodyTextDecoder(provider.GetRequiredService<ILogger<BodyTextDecoder>>()));
        services.TryAddSingleton<IDownloadGateway>(provider => new SupervisorDownloadGateway(provider.GetRequiredService<MailSyncSupervisor>()));
        services.TryAddSingleton(provider => new MessageContentDownloader(
            provider.GetRequiredService<IDownloadGateway>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<ILogger<MessageContentDownloader>>()));
        services.TryAddSingleton<IMessageContentService>(provider => provider.GetRequiredService<MessageContentDownloader>());
        services.TryAddSingleton(provider => new ContentPrefetcher(
            provider.GetRequiredService<MessageContentDownloader>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IMailSyncService>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ContentPrefetcher>>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<ContentPrefetcher>());
        return services;
    }
}
