using MailDesk.Core.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reminders;

/// <summary>把未回覆提醒的介面註冊進相依注入容器。</summary>
internal static class ReminderInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ReminderShell"/>：已知的提醒與需要處理、命令的執行者與可用性、選擇器與閱讀區的提醒通知。
    /// </summary>
    /// <remarks>
    /// 提醒的服務（<see cref="IReminderService"/>，由 <c>AddReminders</c> 註冊）不在容器中時（以範例資料啟動）只有可用性：
    /// 三個命令因帳號狀態而不可用。容器中必須另有外殼的工作脈絡、清單、閱讀區、回饋服務、主視窗與時間來源。
    /// </remarks>
    public static IServiceCollection AddRemindersInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new ReminderShell(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<AttentionService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ILogger<ReminderShell>>(),
            provider.GetService<IReminderService>()));
        return services;
    }
}
