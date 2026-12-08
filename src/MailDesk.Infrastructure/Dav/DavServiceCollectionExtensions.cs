using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Dav;

/// <summary>DAV 核心的相依注入註冊。</summary>
public static class DavServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IDnsServiceLookup"/>（Windows 的 DNS 用戶端）與 <see cref="DavConnector"/>（單一實例）。
    /// 需要容器中有日誌；已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddDav(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDnsServiceLookup, WindowsDnsServiceLookup>();
        services.TryAddSingleton(provider => new DavConnector(
            provider.GetRequiredService<IDnsServiceLookup>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }
}
