using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>把 AI 閘道註冊進相依注入容器。</summary>
public static class AiGatewayServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 AI 的設定（<see cref="AiSettingsServiceCollectionExtensions.AddAiSettings"/>）、<see cref="IAiGateway"/>、
    /// 預設的同意詢問（<see cref="DenyingAiConsentPrompt"/>：沒有介面就一律拒絕，介面以之後的
    /// <c>AddSingleton&lt;IAiConsentPrompt&gt;</c> 取代它），以及啟動時標記中斷的任務、定期清理的主機服務。
    /// 配接器（<see cref="IAiProviderAdapter"/>）由各自的註冊方法加入，可以在這之前或之後呼叫。
    /// </summary>
    /// <param name="services">容器。</param>
    /// <param name="options">時間與數量限制；<see langword="null"/> 時使用 <see cref="AiGatewayOptions.Default"/>。</param>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>，資料庫在啟動主機之前移轉）、設定檔、<see cref="ISecretStore"/> 與日誌。
    /// 以範例資料執行時沒有郵件資料庫，不要註冊閘道：AI 的命令以「尚未設定 AI」說明不可用。
    /// </remarks>
    public static IServiceCollection AddAiGateway(this IServiceCollection services, AiGatewayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAiSettings();
        if (services.Any(d => d.ServiceType == typeof(AiGateway)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAiConsentPrompt>(DenyingAiConsentPrompt.Instance);
        services.AddSingleton(options ?? AiGatewayOptions.Default);
        services.AddSingleton(provider => new AiGateway(
            provider.GetRequiredService<IAiSettingsService>(),
            provider.GetServices<IAiProviderAdapter>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<IAiConsentPrompt>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<AiGatewayOptions>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiGateway>>()));
        services.AddSingleton<IAiGateway>(provider => provider.GetRequiredService<AiGateway>());
        services.AddSingleton<IHostedService>(provider => new AiGatewayMaintenanceService(
            provider.GetRequiredService<AiGateway>(),
            provider.GetRequiredService<AiGatewayOptions>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiGatewayMaintenanceService>>()));
        return services;
    }
}
