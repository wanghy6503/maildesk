using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Folders;

/// <summary>把資料夾與標籤管理的介面註冊進相依注入容器。</summary>
internal static class FolderManagementServiceCollectionExtensions
{
    /// <summary>
    /// 註冊命令的作用對象、可用性與 <see cref="FolderManagementShell"/>。
    /// </summary>
    /// <remarks>
    /// 作用對象與可用性是獨立的單一實例：命令的工作脈絡依它們，而它們不依命令系統。
    /// 執行依容器中的 <see cref="IFolderManagement"/>（由 <c>AddFolderManagement</c> 註冊）；不在容器中時（以範例資料啟動）
    /// 只有可用性，命令都不可用。容器中必須另有外殼的工作脈絡、資料夾窗格、同步狀態、回饋服務、郵件操作的介面與主視窗。
    /// </remarks>
    public static IServiceCollection AddFolderManagementInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new FolderCommandTargets(provider.GetRequiredService<WorkspaceContext>()));
        services.AddSingleton(provider =>
        {
            ILogger logger = provider.GetRequiredService<ILogger<FolderCommandStatus>>();
            return new FolderCommandStatus(
                provider.GetService<IFolderManagement>(),
                provider.GetRequiredService<FolderCommandTargets>(),
                provider.GetRequiredService<SyncStatusViewModel>(),
                provider.GetRequiredService<IMailboxDirectory>(),
                provider.GetRequiredService<SynchronizationContext>(),
                exception => ShellLog.LoadFailed(logger, exception));
        });
        services.AddSingleton(provider => new FolderManagementShell(
            provider.GetRequiredService<FolderCommandTargets>(),
            provider.GetRequiredService<FolderCommandStatus>(),
            provider.GetRequiredService<FolderTreeViewModel>(),
            provider.GetRequiredService<SyncStatusViewModel>(),
            provider.GetRequiredService<MailOperationsShell>(),
            provider.GetRequiredService<CommandDispatcher>(),
            provider.GetRequiredService<ShortcutService>(),
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<IAnnouncer>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<ILogger<FolderManagementShell>>(),
            provider.GetService<IFolderManagement>(),
            provider.GetService<IUndoHistory>()));
        return services;
    }
}
