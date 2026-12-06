using MailDesk.Core.Ai.Proposals;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Proposals;

/// <summary>提案的保存的相依注入註冊。</summary>
public static class AiProposalsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiProposalSink"/>（工具與代理建立提案的入口）與 <see cref="IAiProposalStore"/>（介面的確認路徑），
    /// 兩者是同一個 <see cref="AiProposalStore"/> 單一實例；另註冊主機服務：啟動時把已結束的助手對話中待確認的提案改為已過期、
    /// 上次中斷時處理中的提案改為執行失敗，之後定期把超過期限的提案改為已過期。已註冊過時不覆寫。
    /// 需要容器中已有郵件儲存（<c>AddMailboxStorage</c>）；以範例資料執行時不要呼叫（沒有郵件資料庫）。
    /// </summary>
    public static IServiceCollection AddAiProposals(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new AiProposalStore(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiProposalStore>>()));
        services.TryAddSingleton<IAiProposalSink>(provider => provider.GetRequiredService<AiProposalStore>());
        services.TryAddSingleton<IAiProposalStore>(provider => provider.GetRequiredService<AiProposalStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AiProposalMaintenance>());
        return services;
    }
}
