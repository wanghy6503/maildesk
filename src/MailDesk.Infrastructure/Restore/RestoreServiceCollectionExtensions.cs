using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Restore;

/// <summary>把還原後的暫停與還原核對註冊進相依注入容器。</summary>
public static class RestoreServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IRestoreHold"/>（<see cref="StoredRestoreHold"/> 的單一實例）。重複呼叫不會重複登錄，
    /// 所以每個要檢查暫停的元件（同步、寄送、規則、智慧整理、MCP 伺服器）在自己的註冊方法中呼叫它，閘門因此不會漏掉。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件資料庫的儲存核心（<c>AddStorageCore</c> 或 <c>AddMailboxStorage</c>）與日誌。
    /// 暫停在第一次取用時從資料庫讀出，所以必須在 <see cref="MigrationRunner.Migrate"/> 之後才取用（主機啟動時的服務都符合）。
    /// </remarks>
    public static IServiceCollection AddRestoreHold(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => StoredRestoreHold.Load(
            provider.GetRequiredService<StorageConnectionFactory>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<StoredRestoreHold>>()));
        services.TryAddSingleton<IRestoreHold>(provider => provider.GetRequiredService<StoredRestoreHold>());
        return services;
    }

    /// <summary>
    /// 註冊還原核對（<see cref="IRestoreReview"/>：摘要與恢復），連同 <see cref="AddRestoreHold"/>。重複呼叫不會重複登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>：寫入者的交易參與者含郵件儲存）與寄送的讀取（<c>AddSending</c>）。
    /// 以範例資料執行時沒有郵件資料庫，不要呼叫。
    /// </remarks>
    public static IServiceCollection AddRestoreReview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddRestoreHold();
        services.TryAddSingleton(provider => new RestoreReviewService(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<StoredRestoreHold>(),
            provider.GetRequiredService<ISubmissionReader>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<RestoreReviewService>>()));
        services.TryAddSingleton<IRestoreReview>(provider => provider.GetRequiredService<RestoreReviewService>());
        return services;
    }
}
