using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Outbox;

/// <summary>把待寄匣的介面註冊進相依注入容器。</summary>
internal static partial class OutboxServiceCollectionExtensions
{
    /// <summary>註冊 <see cref="OutboxViewModel"/> 與變更時間的選擇器。</summary>
    /// <remarks>
    /// 寄送的讀取與命令（<c>AddSending</c>）、寄件副本的命令（<c>AddSentCopy</c>）與草稿服務都在容器中時才有待寄匣；
    /// 以範例資料啟動時它們不在，<see cref="OutboxViewModel"/> 解析為 <see langword="null"/>，資料夾窗格不顯示待寄匣。
    /// 容器中必須另有帳號目錄、同步狀態、工作脈絡、回饋服務、介面執行緒的同步內容與開啟撰寫檢視的入口（<c>AddComposeInterface</c>）。
    /// </remarks>
    public static IServiceCollection AddOutboxInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IOutboxSendTimePresenter, OutboxSendTimePresenter>();
        services.AddSingleton(provider =>
        {
            if (provider.GetService<ISubmissionReader>() is not { } reader
                || provider.GetService<ISubmissionCommands>() is not { } commands
                || provider.GetService<ISentCopyCommands>() is not { } copyCommands
                || provider.GetService<IDraftService>() is not { } drafts)
            {
                return null!;
            }

            ILogger<OutboxViewModel> logger = provider.GetRequiredService<ILogger<OutboxViewModel>>();
            return new OutboxViewModel(new OutboxServices(
                reader,
                commands,
                copyCommands,
                drafts,
                provider.GetRequiredService<IComposeLauncher>,
                provider.GetRequiredService<IMailboxDirectory>(),
                provider.GetRequiredService<SyncStatusViewModel>(),
                provider.GetRequiredService<WorkspaceContext>(),
                provider.GetRequiredService<ConfirmationService>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetRequiredService<AttentionService>(),
                provider.GetRequiredService<IOutboxSendTimePresenter>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetRequiredService<SynchronizationContext>())
            {
                ReportFailure = exception => OutboxWorkFailed(logger, exception),
            });
        });
        return services;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the outbox or running an outbox action failed unexpectedly")]
    private static partial void OutboxWorkFailed(ILogger logger, Exception exception);
}
