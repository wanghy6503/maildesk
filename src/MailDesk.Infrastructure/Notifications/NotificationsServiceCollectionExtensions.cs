using MailDesk.Core.Notifications;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Notifications;

/// <summary>把新郵件通知的資料來源註冊進相依注入容器。</summary>
public static class NotificationsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊新郵件通知的資料來源（<see cref="StorageNewMailWatch"/>，同時是 <see cref="INewMailWatch"/> 與交易參與者）。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依登錄的順序呼叫，回報新到達的郵件時，
    /// 郵件儲存在提交前重算的未讀與孤兒狀態已經寫好。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有郵件儲存。</exception>
    public static IServiceCollection AddNewMailWatch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(ITransactionParticipant)))
        {
            throw new InvalidOperationException("AddNewMailWatch must be called after AddMailboxStorage, so that its transaction participant runs after the mail store.");
        }

        services.TryAddSingleton(provider => new StorageNewMailWatch(
            provider.GetRequiredService<IStorageReader>(),
            () => provider.GetRequiredService<IChangeSetFeed>()));
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<StorageNewMailWatch>());
        services.TryAddSingleton<INewMailWatch>(provider => provider.GetRequiredService<StorageNewMailWatch>());
        return services;
    }
}
