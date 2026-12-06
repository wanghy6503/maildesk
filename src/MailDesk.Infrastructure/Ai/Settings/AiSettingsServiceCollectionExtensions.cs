using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Settings;

/// <summary>把 AI 的設定註冊進相依注入容器。</summary>
public static class AiSettingsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiSettingsService"/>、<see cref="IAiModelCatalog"/>（內嵌的資料檔）與 AI 金鑰的機密參照來源
    /// （讓啟動時的機密清理不刪除 AI 的金鑰）。重複呼叫不會重複登錄。
    /// </summary>
    /// <remarks>容器中必須另有 <see cref="ISettingsStore"/>、<see cref="ISecretStore"/> 與日誌。</remarks>
    public static IServiceCollection AddAiSettings(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(IAiSettingsService)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAiModelCatalog>(_ => AiModelCatalog.LoadEmbedded());
        services.AddSingleton<IAiSettingsService>(provider => new AiSettingsService(
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiSettingsService>>()));
        services.AddSingleton<ISecretReferenceSource>(provider => new AiSettingsSecretSource(provider.GetRequiredService<ISettingsStore>()));
        return services;
    }
}
