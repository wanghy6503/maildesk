using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Snooze;

/// <summary>把稍後處理的介面註冊進相依注入容器。</summary>
internal static class SnoozeInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SnoozeShell"/>：命令的執行者與可用性、時間選擇器與閱讀區的稍後處理通知。
    /// </summary>
    /// <remarks>
    /// 稍後處理的服務（<see cref="ISnoozeService"/>，由 <c>AddSnooze</c> 註冊）不在容器中時（以範例資料啟動）只有可用性：
    /// 兩個命令因帳號狀態而不可用。容器中必須另有外殼的清單、閱讀區、回饋服務、主視窗與時間來源。
    /// </remarks>
    public static IServiceCollection AddSnoozeInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new SnoozeShell(
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ILogger<SnoozeShell>>(),
            provider.GetService<ISnoozeService>()));
        return services;
    }
}
