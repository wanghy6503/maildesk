using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Compose;

/// <summary>撰寫助手的相依注入註冊。</summary>
public static class AiComposeServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiComposeAssistant"/>（<see cref="AiComposeAssistant"/>，單一實例）；已註冊過時不覆寫。
    /// 來源郵件的輸入建構與閱讀助手共用，所以一併呼叫 <see cref="AiReadingServiceCollectionExtensions.AddAiReadingActions"/>（已註冊過時不重複）。
    /// </summary>
    /// <remarks>
    /// 需要的服務與 <see cref="AiReadingServiceCollectionExtensions.AddAiReadingActions"/> 相同：AI 閘道、郵件儲存的讀取與討論串的監看、
    /// 閱讀的文字服務與日誌。以範例資料執行時沒有閘道，不要呼叫；撰寫檢視的 AI 選單與面板在沒有這個服務時說明尚未設定 AI。
    /// </remarks>
    public static IServiceCollection AddAiComposeAssistant(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAiReadingActions();
        services.TryAddSingleton<IAiComposeAssistant>(provider => new AiComposeAssistant(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<AiReadingInputBuilder>(),
            provider.GetRequiredService<ILogger<AiComposeAssistant>>()));
        return services;
    }
}
