using System.Globalization;
using System.Security.Cryptography;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Content;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose;

/// <summary>把草稿的建立、編輯與附件註冊進相依注入容器。</summary>
public static class ComposeServiceCollectionExtensions
{
    /// <summary>
    /// 註冊介面使用的 <see cref="IDraftService"/>（<see cref="DraftService"/>）與它的元件：草稿儲存（<c>AddDraftStorage</c>）、
    /// 建立的協調、附件內容的取得與引文的顯示。引言與轉寄標頭依建立當時的介面語言與本地時區。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、內容的下載（<c>AddContentDownloads</c>，提供 <see cref="IMessageContentService"/>）
    /// 與日誌。應用程式啟動時（主視窗出現之前）呼叫一次 <see cref="IDraftService.RecoverAfterCrashAsync"/>。
    /// </remarks>
    public static IServiceCollection AddCompose(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDraftStorage();
        services.TryAddSingleton(provider => new DraftAttachmentWorker(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<IMessageContentService>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<ILogger<DraftAttachmentWorker>>()));
        services.TryAddSingleton(provider => new DraftQuoteRenderer(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<ILogger<MessageRenderer>>()));
        services.TryAddSingleton(provider => new DraftComposer(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<IMessageBodySource>(),
            provider.GetRequiredService<IMessageContentService>(),
            RandomNumberGenerator.Fill,
            () => ComposeStrings.Formatting(CultureInfo.CurrentUICulture, TimeZoneInfo.Local),
            provider.GetRequiredService<ILogger<DraftComposer>>()));
        services.TryAddSingleton(provider => new DraftService(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<DraftComposer>(),
            provider.GetRequiredService<DraftAttachmentWorker>(),
            provider.GetRequiredService<DraftQuoteRenderer>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<DraftService>>()));
        services.TryAddSingleton<IDraftService>(provider => provider.GetRequiredService<DraftService>());
        return services;
    }
}
