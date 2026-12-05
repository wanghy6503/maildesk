using System.Security.Cryptography;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.Freezing;

/// <summary>把凍結（送出前檢查的事實、等待附件、建立寄送）註冊進相依注入容器。</summary>
public static class SendFreezingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ISendFreezer"/>（<see cref="SendFreezer"/>，換新 Message-ID 使用密碼學等級的亂數）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件資料庫的儲存元件、草稿（<c>AddCompose</c>）、MIME 組裝（<c>AddMessageAssembly</c>）
    /// 與寄送的狀態機（<c>AddSending</c>）。
    /// </remarks>
    public static IServiceCollection AddSendFreezing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISendFreezer>(provider => new SendFreezer(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IMessageAssembler>(),
            provider.GetRequiredService<SubmissionStore>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<IDraftService>(),
            provider.GetRequiredService<TimeProvider>(),
            RandomNumberGenerator.Fill,
            provider.GetRequiredService<ILogger<SendFreezer>>()));
        return services;
    }
}
