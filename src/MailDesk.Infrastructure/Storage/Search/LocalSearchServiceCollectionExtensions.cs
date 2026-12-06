using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage.Lists;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>把本機搜尋接到相依注入容器中的討論串清單。</summary>
public static class LocalSearchServiceCollectionExtensions
{
    /// <summary>
    /// 註冊沒有簡繁通用的預設 <see cref="ISearchTextNormalizer"/>（容器中已有時不取代），並以帶有簡繁通用與索引進度的
    /// <see cref="ThreadListSource"/> 取代 <see cref="IThreadListSource"/>：搜尋的檢視因此比對正規化的值，涵蓋範圍顯示索引補上的進度，
    /// 補上期間依進度的通知重新查詢。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫；要顯示索引進度時也在 <see cref="SearchIndexingServiceCollectionExtensions.AddSearchIndexBackfill"/>
    /// 之後呼叫（容器中沒有 <see cref="ISearchIndexStatus"/> 時不顯示進度）。以範例資料執行時不要呼叫，否則會取代範例的清單。
    /// 沒有呼叫時，搜尋的檢視照常有結果，只是不比對正規化的值、不顯示索引進度。
    /// </remarks>
    public static IServiceCollection AddLocalSearch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISearchTextNormalizer>(NoSearchTextNormalizer.Instance);

        // 清單的世代編號以實例計算，所以仍只有一個
        services.Replace(ServiceDescriptor.Singleton<IThreadListSource>(provider => new ThreadListSource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ThreadListSource>>(),
            provider.GetRequiredService<ISearchTextNormalizer>(),
            provider.GetService<ISearchIndexStatus>(),
            provider.GetService<IDisplayConversion>())
        {
            // 有註冊遠端搜尋（AddRemoteSearch）時，搜尋的檢視在第一頁完成之後也在伺服器上搜尋
            RemoteSearch = provider.GetService<IRemoteSearchService>(),
        }));
        return services;
    }
}
