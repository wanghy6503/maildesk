using MailDesk.Core.Conversion;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>把搜尋的簡繁通用（正規化、變體的寫入與背景工作）註冊進相依注入容器。</summary>
public static class SearchTextNormalizationServiceCollectionExtensions
{
    /// <summary>
    /// 註冊以轉換引擎實作的 <see cref="ISearchTextNormalizer"/>（<see cref="ChineseSearchTextNormalizer"/>；不論呼叫的先後，
    /// 都取代 <see cref="LocalSearchServiceCollectionExtensions.AddLocalSearch"/> 註冊的預設實作）、在全文索引之後寫入變體的交易參與者
    /// （<see cref="SearchVariantIndex"/>），以及變體的背景工作（<see cref="SearchVariantBackfill"/>，登錄為主機服務）；
    /// <see cref="ISearchIndexStatus"/> 改為全文索引的補上與變體的重寫合併的進度。本機搜尋、搜尋結果的涵蓋範圍與信內尋找因此都使用簡繁通用。
    /// 重複呼叫不重複註冊。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依註冊的順序呼叫，變體要排在全文索引之後。有
    /// <see cref="SearchIndexingServiceCollectionExtensions.AddSearchIndexBackfill"/> 時，全文索引補上的進度會合併進來（先後不拘）。
    /// </para>
    /// <para>
    /// 容器中必須另有台灣繁體顯示的設定與轉換引擎（<see cref="IDisplayConversion"/> 與 <see cref="IChineseConverter"/>，
    /// 例如 <c>AddDisplayConversion</c>）與日誌。註冊本身不載入轉換引擎；功能關閉時從不載入。以範例資料執行時不要呼叫。
    /// </para>
    /// </remarks>
    public static IServiceCollection AddSearchTextNormalization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(SearchVariantBackfill)))
        {
            return services;
        }

        // 交易參與者只依賴目前的正規化這個沒有相依的物件：正規化器依賴的顯示設定依賴寫入者，寫入者建立時又要取得交易參與者
        services.TryAddSingleton<SearchNormalizationState>();
        services.TryAddSingleton(provider => new ChineseSearchTextNormalizer(
            provider.GetRequiredService<IDisplayConversion>(),
            provider.GetRequiredService<IChineseConverter>(),
            provider.GetRequiredService<SearchNormalizationState>()));
        services.Replace(ServiceDescriptor.Singleton<ISearchTextNormalizer>(provider => provider.GetRequiredService<ChineseSearchTextNormalizer>()));
        services.AddSingleton<ITransactionParticipant>(provider => new SearchVariantIndex(provider.GetRequiredService<SearchNormalizationState>()));

        services.AddSingleton(provider => new SearchVariantBackfill(
            new SearchIndex(provider.GetRequiredService<ContentStore>(), provider.GetRequiredService<BodyTextDecoder>()),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ChineseSearchTextNormalizer>(),
            provider.GetRequiredService<ILogger<SearchVariantBackfill>>(),
            provider.GetService<SearchIndexBackfill>()));
        services.Replace(ServiceDescriptor.Singleton<ISearchIndexStatus>(provider => provider.GetRequiredService<SearchVariantBackfill>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SearchVariantBackfill>());
        return services;
    }
}
