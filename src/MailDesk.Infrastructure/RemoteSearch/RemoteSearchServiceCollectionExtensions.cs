using MailDesk.Core.Content;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>把遠端搜尋註冊進相依注入容器。</summary>
public static class RemoteSearchServiceCollectionExtensions
{
    /// <summary>
    /// 註冊遠端搜尋（<see cref="IRemoteSearchService"/>）與經由同步監督者的執行入口（<see cref="IRemoteSearchGateway"/>，已註冊其他實作時保留它）。
    /// 本機搜尋（<c>AddLocalSearch</c>）開啟的搜尋檢視在第一頁完成之後以它在伺服器上搜尋；沒有註冊時搜尋只有本機的結果，遠端的狀態是空的。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、同步（<c>AddMailSync</c>）與內容的下載（<c>AddContentDownloads</c>）；
    /// 沒有 <see cref="ISearchTextNormalizer"/> 時只送原文。與 <c>AddLocalSearch</c> 的呼叫順序不拘。
    /// </remarks>
    public static IServiceCollection AddRemoteSearch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IRemoteSearchGateway>(provider => new SupervisorRemoteSearchGateway(provider.GetRequiredService<MailSyncSupervisor>()));
        services.TryAddSingleton<IRemoteSearchService>(provider => new RemoteSearchCoordinator(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IMailSyncService>(),
            provider.GetRequiredService<IRemoteSearchGateway>(),
            provider.GetRequiredService<IMessageContentService>(),
            provider.GetService<ISearchTextNormalizer>() ?? NoSearchTextNormalizer.Instance,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<RemoteSearchCoordinator>>()));
        return services;
    }
}
