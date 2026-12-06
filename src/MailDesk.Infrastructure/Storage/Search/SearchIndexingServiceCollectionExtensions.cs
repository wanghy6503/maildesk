using MailDesk.Core.Search;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>把全文索引的背景補上註冊進相依注入容器。</summary>
public static class SearchIndexingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊全文索引的補上（<see cref="SearchIndexBackfill"/>，登錄為主機服務，主機啟動後自動開始）與它的進度
    /// <see cref="ISearchIndexStatus"/>。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>），而且要在它之後呼叫：主機依登錄的順序啟動、相反的順序停止，
    /// 補上因此在儲存的背景維護之後啟動、之前停止。
    /// </remarks>
    public static IServiceCollection AddSearchIndexBackfill(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => new SearchIndexBackfill(
            new SearchIndex(provider.GetRequiredService<ContentStore>(), provider.GetRequiredService<BodyTextDecoder>()),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ILogger<SearchIndexBackfill>>()));
        services.TryAddSingleton<ISearchIndexStatus>(provider => provider.GetRequiredService<SearchIndexBackfill>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SearchIndexBackfill>());
        return services;
    }
}
