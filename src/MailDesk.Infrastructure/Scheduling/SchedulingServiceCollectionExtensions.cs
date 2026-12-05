using MailDesk.Core.Scheduling;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Scheduling;

/// <summary>把本機排程的寫入、讀取與排程服務註冊進相依注入容器。</summary>
public static class SchedulingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ScheduleStore"/>、<see cref="IScheduleReader"/>、<see cref="ScheduleService"/>（同時是
    /// <see cref="ILocalScheduler"/> 與主機服務）。處理常式由各功能以 <see cref="IScheduleHandler"/> 登錄，
    /// 同一種類登錄了不只一個時，建立排程服務（主機啟動）就失敗並說明是哪一個種類。
    /// </summary>
    /// <remarks>
    /// 容器中必須已有郵件資料庫的儲存元件（寫入者與讀取端）。容器中有 <see cref="ISubmissionReader"/> 時，
    /// 寄送的每次改變都讓排程服務重新評估：寄送會不經 <see cref="ScheduleStore"/> 直接寫入與取消自己的排程。
    /// 桌面程式要在系統從睡眠恢復與系統時間改變時呼叫 <see cref="ILocalScheduler.Reevaluate"/>。
    /// </remarks>
    public static IServiceCollection AddScheduling(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new ScheduleStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IScheduleReader>(provider => new StorageScheduleReader(provider.GetRequiredService<IStorageReader>()));
        services.TryAddSingleton(provider =>
        {
            var service = new ScheduleService(
                provider.GetRequiredService<IStorageWriter>(),
                provider.GetRequiredService<ScheduleStore>(),
                provider.GetServices<IScheduleHandler>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<ScheduleService>>());
            if (provider.GetService<ISubmissionReader>() is { } submissions)
            {
                // 兩者都是單例、一起結束，所以不取消訂閱；服務停止之後的通知不做任何事
                submissions.Changed += (_, _) => service.Reevaluate();
            }

            return service;
        });
        services.TryAddSingleton<ILocalScheduler>(provider => provider.GetRequiredService<ScheduleService>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<ScheduleService>());
        return services;
    }
}
