using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Maintenance;

/// <summary>把快取與帳號資料的管理註冊進相依注入容器。</summary>
public static class MaintenanceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊用量與快取清除（<see cref="IStorageMaintenance"/>）、全文索引的重建（<see cref="ISearchIndexRebuild"/>）、
    /// 移除帳號的流程（<see cref="IAccountRemoval"/>）、逐帳號設定的清理（智慧整理與信箱存取授權的清理者，
    /// 以及 <see cref="AccountSettingsCleanup"/>），與啟動後清理已不存在的帳號的設定的主機服務。
    /// </summary>
    /// <remarks>
    /// 只在有郵件資料庫時呼叫（不是範例資料）：啟動後的清理以資料庫中的帳號為準，沒有資料庫時會移除所有逐帳號設定。
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、帳號的用例（<c>AddAccounts</c>）、智慧整理（<c>AddSmartTriage</c>）
    /// 與信箱存取（<c>AddMailboxAccess</c>）；AI 閘道與本機封存有註冊時才使用。介面層擁有的逐帳號設定（資料夾窗格、通知）
    /// 由介面層另外登錄 <see cref="IAccountSettingsCleaner"/>。
    /// </remarks>
    public static IServiceCollection AddMaintenance(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAccountSettingsCleaner>(provider => provider.GetRequiredService<SmartTriageSettingsService>());
        services.AddSingleton<IAccountSettingsCleaner>(provider => provider.GetRequiredService<MailboxAccessPolicy>());
        services.TryAddSingleton(provider => new AccountSettingsCleanup(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetServices<IAccountSettingsCleaner>(),
            provider.GetRequiredService<ILogger<AccountSettingsCleanup>>()));
        services.AddSingleton<IHostedService>(provider => new AccountSettingsStartupCleanup(
            provider.GetRequiredService<AccountSettingsCleanup>(),
            provider.GetRequiredService<ILogger<AccountSettingsStartupCleanup>>()));

        services.TryAddSingleton<IAccountRemoval>(provider => new AccountRemovalService(
            provider.GetRequiredService<IAccountUseCases>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<AccountSettingsCleanup>(),
            provider.GetService<ISmartTriageSettings>(),
            provider.GetService<IMailboxAccessPolicy>(),
            provider.GetService<ILocalArchiveMessageCounter>(),
            provider.GetRequiredService<ILogger<AccountRemovalService>>()));

        services.TryAddSingleton<IStorageMaintenance>(provider =>
        {
            ProfileLayout profile = provider.GetRequiredService<ProfileLayout>();
            return new StorageMaintenanceService(
                profile.DatabaseFile,
                profile.ContentDirectory,
                provider.GetRequiredService<IStorageReader>(),
                provider.GetRequiredService<IStorageWriter>(),
                provider.GetRequiredService<MailStore>(),
                provider.GetRequiredService<ContentStore>(),
                provider.GetServices<IContentReferenceSource>(),
                provider.GetService<IAiGateway>(),
                provider.GetRequiredService<ILogger<StorageMaintenanceService>>());
        });

        services.TryAddSingleton<ISearchIndexRebuild>(provider => new SearchIndexRebuildService(
            new SearchIndex(provider.GetRequiredService<ContentStore>(), provider.GetRequiredService<BodyTextDecoder>()),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ILogger<SearchIndexRebuildService>>()));
        return services;
    }
}
