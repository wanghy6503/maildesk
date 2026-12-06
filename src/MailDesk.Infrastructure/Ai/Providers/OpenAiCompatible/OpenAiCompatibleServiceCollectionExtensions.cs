using MailDesk.Core.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>把 OpenAI 相容的配接器註冊進相依注入容器。</summary>
public static class OpenAiCompatibleServiceCollectionExtensions
{
    /// <summary>
    /// 把 <see cref="OpenAiCompatibleAdapter"/> 加入 <see cref="IAiProviderAdapter"/> 的集合（重複呼叫不會重複加入），
    /// 使用 <see cref="OpenAiCompatibleAdapter.CreateHttpClient"/> 建立的專屬用戶端。整個程序只有一個，與容器同生命週期。
    /// 閘道以 <c>IEnumerable&lt;IAiProviderAdapter&gt;</c> 取得全部配接器，依 <see cref="IAiProviderAdapter.Kind"/> 選用。
    /// </summary>
    /// <remarks>容器中必須另有日誌；沒有 <see cref="TimeProvider"/> 時註冊系統時間。</remarks>
    public static IServiceCollection AddOpenAiCompatibleAdapter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProviderAdapter, OpenAiCompatibleAdapter>(provider => new OpenAiCompatibleAdapter(
            OpenAiCompatibleAdapter.CreateHttpClient(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OpenAiCompatibleAdapter>>())));
        return services;
    }
}
