using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reminders;

/// <summary>把未回覆提醒註冊進相依注入容器。</summary>
public static class ReminderServiceCollectionExtensions
{
    /// <summary>
    /// 註冊提醒的交易參與者（<see cref="ReminderMailWatcher"/>）與提醒的服務（<see cref="ReminderService"/>，
    /// 同時是 <see cref="IReminderService"/>、種類 <c>reminder</c> 的排程處理常式與主機服務）。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依登錄的順序呼叫，判斷回覆時讀取的是郵件儲存在提交前重算的
    /// 草稿、可見與孤兒狀態。容器中另外要有本機排程（<c>AddScheduling</c>，先後不拘）；有寄送（<c>AddSending</c>）時，
    /// 撰寫時設定的提醒在寄送被接受之後建立。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有郵件儲存。</exception>
    public static IServiceCollection AddReminders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(MailStore)) || !services.Any(d => d.ServiceType == typeof(ITransactionParticipant)))
        {
            throw new InvalidOperationException("AddReminders must be called after AddMailboxStorage, so that its transaction participant runs after the mail store.");
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(_ => new ReminderMailWatcher());
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<ReminderMailWatcher>());
        services.TryAddSingleton(provider => new ReminderService(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ScheduleStore>(),
            provider.GetRequiredService<ReminderMailWatcher>(),
            provider.GetService<SubmissionChangeNotifier>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<ReminderService>>()));
        services.TryAddSingleton<IReminderService>(provider => provider.GetRequiredService<ReminderService>());
        services.AddSingleton<IScheduleHandler>(provider => provider.GetRequiredService<ReminderService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<ReminderService>());
        return services;
    }
}
