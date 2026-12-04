using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Operations;

/// <summary>把郵件操作的介面註冊進相依注入容器。</summary>
internal static class MailOperationsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊郵件操作需要的事實、可用性、標籤的三態與 <see cref="MailOperationsShell"/>。
    /// </summary>
    /// <remarks>
    /// 執行動作與復原依容器中的 <see cref="IMailOperations"/> 與 <see cref="IUndoHistory"/>（由郵件儲存註冊）；
    /// 兩者有任何一個不在容器中時（以範例資料啟動）只有可用性，郵件操作與復原都不可用。
    /// 容器中必須另有外殼的工作脈絡、清單、閱讀區、同步狀態、回饋服務與主視窗。
    /// </remarks>
    public static IServiceCollection AddMailOperationsInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new WorkspaceOperationFacts(
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<SyncStatusViewModel>(),
            provider.GetRequiredService<SynchronizationContext>()));
        services.AddSingleton(provider => new MailCommandAvailability(
            provider.GetRequiredService<WorkspaceOperationFacts>(),
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetService<IUndoHistory>(),
            provider.GetRequiredService<SynchronizationContext>()));
        services.AddSingleton<IThreadLabels>(provider => new ThreadLocationLabels(
            provider.GetRequiredService<IThreadReader>(),
            provider.GetRequiredService<WorkspaceOperationFacts>()));
        services.AddSingleton(provider => new MailOperationsShell(
            provider.GetRequiredService<WorkspaceOperationFacts>(),
            provider.GetRequiredService<MailCommandAvailability>(),
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<CommandDispatcher>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<IAnnouncer>(),
            provider.GetRequiredService<IThreadLabels>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<ILogger<MailOperationsShell>>(),
            provider.GetService<IMailOperations>(),
            provider.GetService<IUndoHistory>()));
        return services;
    }
}
