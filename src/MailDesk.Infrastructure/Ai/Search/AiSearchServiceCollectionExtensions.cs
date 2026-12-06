using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Search;

/// <summary>自然語言搜尋的相依注入註冊。</summary>
public static class AiSearchServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiSearchConverter"/>（<see cref="AiSearchConverter"/>，單一實例）；已註冊過時不覆寫。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有 AI 閘道（<c>AddAiGateway</c>）與日誌。今天的日期取自容器中的 <see cref="TimeProvider"/>，沒有時使用系統時間。
    /// 以範例資料執行時沒有閘道，不要呼叫；搜尋列的「以描述搜尋」在沒有這個服務時不可用。
    /// </remarks>
    public static IServiceCollection AddAiSearchConversion(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAiSearchConverter>(provider => new AiSearchConverter(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiSearchConverter>>()));
        return services;
    }
}
