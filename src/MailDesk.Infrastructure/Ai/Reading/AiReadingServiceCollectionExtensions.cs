using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Inputs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Reading;

/// <summary>閱讀助手的相依注入註冊。</summary>
public static class AiReadingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="AiReadingInputBuilder"/> 與 <see cref="IAiReadingAssistant"/>（<see cref="AiReadingAssistant"/>），都是單一實例；已註冊過時不覆寫。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有：AI 閘道（<c>AddAiGateway</c>）、郵件儲存的讀取與討論串的監看（<c>AddMailboxStorage</c>）、
    /// 閱讀的文字服務（<c>AddRendering</c>）與日誌。內文的按需下載（<see cref="IMessageContentService"/>）有註冊時使用，
    /// 沒有時缺少的內文直接成為缺口。以範例資料執行時沒有閘道，不要呼叫。
    /// </remarks>
    public static IServiceCollection AddAiReadingActions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new AiReadingInputBuilder(
            provider.GetRequiredService<IThreadReader>(),
            provider.GetRequiredService<IMessageBodySource>(),
            provider.GetRequiredService<IMessageTextSource>(),
            provider.GetService<IMessageContentService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiReadingInputBuilder>>()));
        services.TryAddSingleton<IAiReadingAssistant>(provider => new AiReadingAssistant(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<AiReadingInputBuilder>(),
            provider.GetRequiredService<IThreadReader>(),
            provider.GetRequiredService<IThreadContentWatcher>(),
            provider.GetRequiredService<ILogger<AiReadingAssistant>>()));
        return services;
    }
}
