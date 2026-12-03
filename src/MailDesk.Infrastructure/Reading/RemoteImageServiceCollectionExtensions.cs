using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reading;

/// <summary>把遠端圖片的代取註冊進相依注入容器。</summary>
public static class RemoteImageServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IRemoteImageFetcher"/>（<see cref="RemoteImageFetcher"/>，使用作業系統的名稱解析與連線；已註冊其他實作時保留它）。
    /// 整個程序只有一個，快取與同時取得數的上限因此是全程序共用的。
    /// </summary>
    /// <remarks>容器中必須另有日誌；沒有 <see cref="TimeProvider"/> 時註冊系統時間。</remarks>
    public static IServiceCollection AddRemoteImages(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IRemoteImageFetcher>(provider => new RemoteImageFetcher(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<RemoteImageFetcher>>()));
        return services;
    }
}
