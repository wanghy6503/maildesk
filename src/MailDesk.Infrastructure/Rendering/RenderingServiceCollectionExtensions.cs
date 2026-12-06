using MailDesk.Core.Conversion;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>把內容管線註冊進相依注入容器。</summary>
public static class RenderingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊單一安全渲染服務 <see cref="IMessageRenderer"/>（<see cref="MessageRenderer"/>，整個程序一個，快取在它之中）、
    /// 同一個實例提供的內文文字 <see cref="IMessageTextSource"/>，以及讀取已下載部分的 <see cref="IMessagePartContent"/>（已註冊其他實作時保留它）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>，提供 <c>IStorageReader</c> 與 <c>ContentStore</c>）、
    /// 代取遠端圖片的 <see cref="IRemoteImageFetcher"/>（由閱讀主機註冊），以及日誌。
    /// 容器中有轉換引擎（<see cref="IChineseConverter"/>）、台灣繁體顯示的設定（<see cref="IDisplayConversion"/>）與衍生內容快取
    /// （<see cref="DerivedContentCache"/>）時一併使用；沒有時請求的轉換一律顯示原文、沒有衍生內容快取。
    /// </remarks>
    public static IServiceCollection AddMessageRendering(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMessagePartContent, MessagePartContent>();
        services.TryAddSingleton(provider => new MessageRenderer(
            provider.GetRequiredService<IMessagePartContent>(),
            provider.GetRequiredService<IRemoteImageFetcher>(),
            provider.GetRequiredService<ILogger<MessageRenderer>>(),
            provider.GetService<IChineseConverter>(),
            provider.GetService<IDisplayConversion>(),
            provider.GetService<DerivedContentCache>()));
        services.TryAddSingleton<IMessageRenderer>(provider => provider.GetRequiredService<MessageRenderer>());
        services.TryAddSingleton<IMessageTextSource>(provider => provider.GetRequiredService<MessageRenderer>());
        return services;
    }
}
