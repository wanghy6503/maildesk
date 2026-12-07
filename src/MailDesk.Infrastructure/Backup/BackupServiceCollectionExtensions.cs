using System.Reflection;
using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Backup;

/// <summary>備份與還原的相依注入註冊。</summary>
public static class BackupServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IBackupService"/> 與 <see cref="IRestoreService"/>（單一實例）。重複呼叫不會重複登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有：設定檔配置（<see cref="ProfileLayout"/>）、郵件資料庫的儲存與內容檔案區（<c>AddMailboxStorage</c>，含所有的內容參照來源；
    /// 備份包含的使用者內容依各來源的 <see cref="IContentReferenceSource.IsEvictable"/> 決定）、時間與日誌。
    /// <see cref="ILocalArchiveMessageCounter"/> 有登錄時，清單與「目前的設定檔是否沒有資料」計入本機封存的郵件。
    /// 以範例資料執行時不要呼叫（沒有郵件資料庫）。
    /// </remarks>
    public static IServiceCollection AddBackup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IBackupService>(provider => new BackupService(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<StorageConnectionFactory>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetServices<IContentReferenceSource>(),
            provider.GetService<ILocalArchiveMessageCounter>(),
            provider.GetRequiredService<TimeProvider>(),
            AppVersion(),
            provider.GetRequiredService<ILogger<BackupService>>()));
        services.TryAddSingleton<IRestoreService>(provider => new RestoreService(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetService<ILocalArchiveMessageCounter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>()));
        return services;
    }

    /// <summary>應用程式的版本：所有產品組件的版本相同，以這個組件的資訊版本為準。</summary>
    private static string AppVersion() =>
        typeof(BackupService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
}
