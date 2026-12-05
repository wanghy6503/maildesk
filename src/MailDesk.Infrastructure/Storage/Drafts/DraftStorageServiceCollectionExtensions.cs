using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>把草稿的儲存註冊進相依注入容器。</summary>
public static class DraftStorageServiceCollectionExtensions
{
    /// <summary>
    /// 註冊草稿儲存（<see cref="DraftStore"/>，同時是寄送的 <see cref="IDraftSubmissionParticipant"/>）、草稿的變動通知
    /// （<see cref="DraftChangeFeed"/>），以及草稿附件的內容參照來源（不可回收）。
    /// </summary>
    /// <remarks>容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）：本機草稿郵件經由同一個郵件儲存寫入與重算。</remarks>
    public static IServiceCollection AddDraftStorage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new DraftStore(provider.GetRequiredService<MailStore>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IDraftSubmissionParticipant>(provider => provider.GetRequiredService<DraftStore>());
        services.TryAddSingleton(provider => new DraftChangeFeed(provider.GetRequiredService<ILogger<DraftChangeFeed>>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContentReferenceSource, DraftAttachmentContentSource>());
        return services;
    }
}
