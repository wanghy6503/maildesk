using MailDesk.Core.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reading;

/// <summary>把一鍵退訂的送出註冊進相依注入容器。</summary>
public static class OneClickUnsubscribeServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IOneClickUnsubscriber"/>（<see cref="OneClickUnsubscriber"/>，使用 <see cref="OneClickUnsubscriber.CreateHttpClient"/>
    /// 建立的專屬用戶端；已註冊其他實作時保留它）。整個程序只有一個，與容器同生命週期。
    /// </summary>
    /// <remarks>容器中必須另有日誌；沒有 <see cref="TimeProvider"/> 時註冊系統時間。</remarks>
    public static IServiceCollection AddOneClickUnsubscribe(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOneClickUnsubscriber>(provider => new OneClickUnsubscriber(
            OneClickUnsubscriber.CreateHttpClient(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OneClickUnsubscriber>>()));
        return services;
    }
}
