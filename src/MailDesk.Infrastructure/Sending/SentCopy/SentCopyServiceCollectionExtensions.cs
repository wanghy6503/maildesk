using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.SentCopy;

/// <summary>把提交成功之後的處理（寄件副本、核對、送出後的處理）註冊進相依注入容器。</summary>
public static class SentCopyServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SentCopyStore"/>、待寄匣的 <see cref="ISentCopyCommands"/>、<see cref="PostSendProcessor"/>，
    /// 以及登錄為寄出類工作來源的 <see cref="SentCopyWorkSource"/>：每個帳號的同步執行者啟動時建立自己的寄件副本工作。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>，含郵件操作）、寄送（<c>AddSending</c>）與同步（<c>AddMailSync</c>，
    /// 它在建立執行者時取得所有寄出類工作的來源）。
    /// </remarks>
    public static IServiceCollection AddSentCopy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new SentCopyStore(
            provider.GetRequiredService<SubmissionChangeNotifier>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SentCopyStore>>()));
        services.TryAddSingleton<ISentCopyCommands>(provider => new SentCopyCommands(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<SentCopyStore>()));
        services.TryAddSingleton(provider => new PostSendProcessor(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<SubmissionStore>(),
            provider.GetRequiredService<MailOperations>(),
            provider.GetRequiredService<ILogger<PostSendProcessor>>()));
        services.TryAddSingleton(provider => new SentCopyWorkSource(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<SentCopyStore>(),
            provider.GetRequiredService<SubmissionService>(),
            provider.GetRequiredService<PostSendProcessor>(),
            provider.GetRequiredService<SubmissionChangeNotifier>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboundWorkSource, SentCopyWorkSource>(provider => provider.GetRequiredService<SentCopyWorkSource>()));
        return services;
    }
}
