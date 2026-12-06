using MailDesk.Core.Conversion;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>把台灣繁體顯示的設定、優先序與衍生內容快取註冊進相依注入容器。</summary>
public static class DisplayConversionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IDisplayConversion"/>（<see cref="DisplayConversionService"/>，整個程序一個）與啟動時讀取帳號覆寫的主機服務，
    /// 並註冊轉換引擎（<see cref="ChineseConversionServiceCollectionExtensions.AddChineseConversion"/>，已註冊時保留）。
    /// 清單（<c>ThreadListSource</c>）與內容管線（<c>MessageRenderer</c>）在容器中有它時轉換主旨、摘要與內文。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有設定（<see cref="ISettingsStore"/>）與日誌。有郵件資料庫（<c>AddMailboxStorage</c>）時帳號覆寫保存在資料庫；
    /// 以範例資料執行時只有全域的設定。註冊本身不載入轉換引擎。
    /// </remarks>
    public static IServiceCollection AddDisplayConversion(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddChineseConversion();
        services.TryAddSingleton(provider => new DisplayConversionService(
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<IChineseConverter>(),
            provider.GetRequiredService<ILogger<DisplayConversionService>>(),
            provider.GetService<IStorageReader>(),
            provider.GetService<IStorageWriter>(),
            provider.GetService<IChangeSetFeed>()));
        services.TryAddSingleton<IDisplayConversion>(provider => provider.GetRequiredService<DisplayConversionService>());
        services.AddSingleton<IHostedService>(provider => new DisplayConversionStartup(
            provider.GetRequiredService<DisplayConversionService>(),
            provider.GetRequiredService<ILogger<DisplayConversionStartup>>()));
        return services;
    }

    /// <summary>
    /// 註冊內文的衍生內容快取（<see cref="DerivedContentCache"/>）、它參照的內容檔案的來源（內容檔案區的清理因此保留它們），
    /// 以及每小時回收一次的主機服務。只在有郵件資料庫時呼叫（以範例資料執行時不要呼叫）。
    /// </summary>
    /// <remarks>容器中必須另有郵件儲存（<c>AddMailboxStorage</c>：讀取、寫入與 <see cref="ContentStore"/>）、時間來源與日誌。</remarks>
    public static IServiceCollection AddDerivedContentCache(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => new DerivedContentCache(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<DerivedContentCache>>()));
        services.AddSingleton<IContentReferenceSource>(_ => new DerivedContentReferenceSource());
        services.AddSingleton<IHostedService>(provider => new DerivedContentMaintenance(
            provider.GetRequiredService<DerivedContentCache>(),
            provider.GetServices<IContentReferenceSource>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<DerivedContentMaintenance>>()));
        return services;
    }
}
