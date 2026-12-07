using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>把操作日誌、它的讀取與郵件操作的入口註冊進相依注入容器。</summary>
public static class MailOperationsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊動作策略、操作日誌（寫入端）、日誌的唯讀讀取、<see cref="MailOperations"/>（同時是 <see cref="IMailOperations"/>）、
    /// <see cref="IOperationActivity"/> 與 <see cref="IUndoHistory"/>。
    /// </summary>
    /// <remarks>
    /// 策略是沒有狀態的純邏輯，以單一實例共用；測試可以先註冊自己的策略取代它。
    /// 日誌與郵件儲存必須在同一個容器中，重算由郵件儲存作為交易參與者在提交前執行。
    /// </remarks>
    public static IServiceCollection AddMailOperations(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IMailActionPlanner, MailActionPlanner>();
        services.TryAddSingleton(provider => new OperationLog(provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IOperationReader>(provider => new StorageOperationReader(provider.GetRequiredService<IStorageReader>()));
        // 郵件儲存（AddMailboxStorage）在容器中時，本機封存的討論串經由它直接改變本機副本
        services.TryAddSingleton(provider => new MailOperations(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<OperationLog>(),
            provider.GetRequiredService<IMailActionPlanner>(),
            provider.GetService<MailStore>()));
        services.TryAddSingleton<IMailOperations>(provider => provider.GetRequiredService<MailOperations>());
        services.TryAddSingleton<IOperationActivity>(provider => new OperationActivity(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IOperationReader>(),
            provider.GetRequiredService<OperationLog>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<ILogger<OperationActivity>>()));
        services.TryAddSingleton<IUndoHistory>(provider => new UndoHistory(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<OperationLog>(),
            provider.GetRequiredService<ILogger<UndoHistory>>(),
            provider.GetService<MailStore>()));
        return services;
    }
}
