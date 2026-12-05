using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending;

/// <summary>把寄送的狀態機、讀取、命令、排程的擁有者與快照的內容參照註冊進相依注入容器。</summary>
public static class SendingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SubmissionStore"/>、<see cref="SubmissionService"/>（同時是 <see cref="ISubmissionCommands"/>）、
    /// <see cref="ISubmissionReader"/>、寄送排程的 <see cref="IScheduleHandler"/>，以及快照的 <see cref="IContentReferenceSource"/>。
    /// </summary>
    /// <remarks>
    /// 容器中必須已有郵件資料庫的儲存元件（寫入者、讀取端與變更集），以及由草稿儲存提供的 <see cref="IDraftSubmissionParticipant"/>。
    /// 啟動流程要在寄送工作者開始之前呼叫 <see cref="SubmissionService.RecoverInterruptedAsync"/>。
    /// </remarks>
    public static IServiceCollection AddSending(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new SubmissionChangeNotifier(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IChangeSetFeed>()));
        services.TryAddSingleton(provider => new SubmissionStore(
            provider.GetRequiredService<IDraftSubmissionParticipant>(),
            provider.GetRequiredService<SubmissionChangeNotifier>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SubmissionStore>>()));
        services.TryAddSingleton(provider => new SubmissionService(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<SubmissionStore>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISubmissionCommands>(provider => provider.GetRequiredService<SubmissionService>());
        services.TryAddSingleton<ISubmissionReader>(provider => new StorageSubmissionReader(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<SubmissionChangeNotifier>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IScheduleHandler>(provider => new SendScheduleHandler(provider.GetRequiredService<SubmissionStore>()));
        services.AddSingleton<IContentReferenceSource>(_ => new SubmissionContentSource());
        return services;
    }
}
