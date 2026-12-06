using MailDesk.Core.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>把 Anthropic 的配接器註冊進相依注入容器。</summary>
public static class AnthropicServiceCollectionExtensions
{
    /// <summary>
    /// 把 <see cref="AnthropicAdapter"/> 加入 <see cref="IAiProviderAdapter"/> 的集合（重複呼叫不會重複加入）。
    /// 整個程序只有一個，與容器同生命週期（它擁有自己的連線，容器處置時關閉）。
    /// 閘道以 <c>IEnumerable&lt;IAiProviderAdapter&gt;</c> 取得全部配接器，依 <see cref="IAiProviderAdapter.Kind"/> 選用。
    /// </summary>
    /// <remarks>容器中必須另有日誌；沒有 <see cref="TimeProvider"/> 時註冊系統時間。</remarks>
    public static IServiceCollection AddAnthropicAdapter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProviderAdapter, AnthropicAdapter>(provider => new AnthropicAdapter(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AnthropicAdapter>>())));
        return services;
    }
}
