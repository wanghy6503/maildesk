using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.ActivityDetails;

/// <summary>把活動明細與需要處理的介面註冊進相依注入容器。</summary>
internal static class ActivityServiceCollectionExtensions
{
    /// <summary>註冊 <see cref="ActivityShell"/>。</summary>
    /// <remarks>
    /// 日誌的讀取與重試、放棄依容器中的 <see cref="IOperationActivity"/>（由郵件儲存的郵件操作註冊）；
    /// 它不在容器中時（以範例資料啟動）活動明細永遠是空的。容器中必須另有外殼的工作脈絡、清單、閱讀區、
    /// 同步狀態與回饋服務。
    /// </remarks>
    public static IServiceCollection AddActivityDetails(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new ActivityShell(
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<SyncStatusViewModel>(),
            provider.GetRequiredService<StatusBarService>(),
            provider.GetRequiredService<AttentionService>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ILogger<ActivityShell>>(),
            provider.GetService<IOperationActivity>(),
            provider.GetService<IThreadReader>()));
        return services;
    }
}
