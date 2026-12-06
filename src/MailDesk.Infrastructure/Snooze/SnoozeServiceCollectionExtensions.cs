using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Snooze;

/// <summary>把稍後處理註冊進相依注入容器。</summary>
public static class SnoozeServiceCollectionExtensions
{
    /// <summary>
    /// 註冊提早喚回的交易參與者（<see cref="SnoozeReplyRecorder"/>）與稍後處理的服務（<see cref="SnoozeService"/>，
    /// 同時是 <see cref="ISnoozeService"/>、種類 <c>snooze</c> 的排程處理常式與主機服務）。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依登錄的順序呼叫，判斷新郵件時讀取的是郵件儲存在提交前重算的
    /// 草稿、可見與孤兒狀態。容器中另外要有本機排程（<c>AddScheduling</c>，先後不拘）；有 <see cref="ISettingsStore"/> 時
    /// 「收到新回覆時提早喚回」保存在設定的 <see cref="SnoozePreferences.SectionName"/> 區段。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有郵件儲存。</exception>
    public static IServiceCollection AddSnooze(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(MailStore)) || !services.Any(d => d.ServiceType == typeof(ITransactionParticipant)))
        {
            throw new InvalidOperationException("AddSnooze must be called after AddMailboxStorage, so that its transaction participant runs after the mail store.");
        }

        services.TryAddSingleton(provider => new SnoozeReplyRecorder(provider.GetService<ISettingsStore>()));
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<SnoozeReplyRecorder>());
        services.TryAddSingleton(provider => new SnoozeService(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ScheduleStore>(),
            provider.GetRequiredService<MailOperations>(),
            provider.GetRequiredService<SnoozeReplyRecorder>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SnoozeService>>()));
        services.TryAddSingleton<ISnoozeService>(provider => provider.GetRequiredService<SnoozeService>());
        services.AddSingleton<IScheduleHandler>(provider => provider.GetRequiredService<SnoozeService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SnoozeService>());
        return services;
    }
}
