using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>把內容管線註冊進相依注入容器。</summary>
public static class RenderingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊單一安全渲染服務 <see cref="IMessageRenderer"/>（<see cref="MessageRenderer"/>，整個程序一個，快取在它之中），
    /// 以及讀取已下載部分的 <see cref="IMessagePartContent"/>（已註冊其他實作時保留它）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>，提供 <c>IStorageReader</c> 與 <c>ContentStore</c>）、
    /// 代取遠端圖片的 <see cref="IRemoteImageFetcher"/>（由閱讀主機註冊），以及日誌。
    /// </remarks>
    public static IServiceCollection AddMessageRendering(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMessagePartContent, MessagePartContent>();
        services.TryAddSingleton<IMessageRenderer>(provider => new MessageRenderer(
            provider.GetRequiredService<IMessagePartContent>(),
            provider.GetRequiredService<IRemoteImageFetcher>(),
            provider.GetRequiredService<ILogger<MessageRenderer>>()));
        return services;
    }
}
