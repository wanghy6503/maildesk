using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>信箱存取政策、信箱工具與稽核的相依注入註冊。</summary>
public static class MailboxAccessServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IMailboxAccessPolicy"/> 與 <see cref="IMailboxGrantDefaults"/>（同一個 <see cref="MailboxAccessPolicy"/>）、
    /// <see cref="IAiAccessAudit"/>（<see cref="AiAccessAuditStore"/>）與 <see cref="IMailboxTools"/>（<see cref="MailboxTools"/>），都是單一實例；
    /// 已註冊過時不覆寫。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有：設定（<see cref="ISettingsStore"/>）、郵件儲存（<c>AddMailboxStorage</c>）、閱讀的文字服務（<c>AddRendering</c>）、
    /// 寄件身分與收件者的自動完成，以及提案的入口 <see cref="IAiProposalSink"/>。缺少時在第一次取用 <see cref="IMailboxTools"/> 時失敗，
    /// 不會以沒有提案入口的工具執行。搜尋的正規化與索引進度在容器中有註冊時使用，沒有時不使用。以範例資料執行時不要呼叫。
    /// </remarks>
    public static IServiceCollection AddMailboxAccess(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new MailboxAccessPolicy(
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ILogger<MailboxAccessPolicy>>()));
        services.TryAddSingleton<IMailboxAccessPolicy>(provider => provider.GetRequiredService<MailboxAccessPolicy>());
        services.TryAddSingleton<IMailboxGrantDefaults>(provider => provider.GetRequiredService<MailboxAccessPolicy>());
        services.TryAddSingleton(provider => new AiAccessAuditStore(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IAiAccessAudit>(provider => provider.GetRequiredService<AiAccessAuditStore>());
        services.TryAddSingleton<IMailboxTools>(provider => new MailboxTools(
            provider.GetRequiredService<IMailboxAccessPolicy>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetService<ISearchTextNormalizer>() ?? NoSearchTextNormalizer.Instance,
            provider.GetService<ISearchIndexStatus>(),
            provider.GetRequiredService<IThreadReader>(),
            provider.GetRequiredService<IMessageBodySource>(),
            provider.GetRequiredService<IMessageTextSource>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<IIdentityDirectory>(),
            provider.GetRequiredService<IRecipientSuggestions>(),
            provider.GetRequiredService<IAiProposalSink>(),
            provider.GetRequiredService<AiAccessAuditStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<MailboxTools>>()));
        return services;
    }
}
