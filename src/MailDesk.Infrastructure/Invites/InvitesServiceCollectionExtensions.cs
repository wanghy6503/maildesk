using System.Security.Cryptography;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Invites;

/// <summary>會議邀請的相依注入註冊。</summary>
public static class InvitesServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IMessageInvites"/>（<see cref="StorageMessageInvites"/>，單一實例；回覆的 Message-ID 使用密碼學等級的亂數）。
    /// 已註冊過時不覆寫。以範例資料執行時不要呼叫（沒有郵件資料庫與寄送）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、內容的下載（<c>AddContentDownloads</c>）、寄件身分（<c>AddIdentityDirectory</c>）、
    /// 草稿（<c>AddCompose</c> 或 <c>AddDraftStorage</c>）、MIME 組裝（<c>AddMessageAssembly</c>）、寄送（<c>AddSending</c>）與凍結（<c>AddSendFreezing</c>）。
    /// </remarks>
    public static IServiceCollection AddInvites(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IMessageInvites>(provider => new StorageMessageInvites(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IMessageContentService>(),
            provider.GetRequiredService<IIdentityDirectory>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<ISendFreezer>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            RandomNumberGenerator.Fill,
            provider.GetRequiredService<ILogger<StorageMessageInvites>>()));
        return services;
    }
}
