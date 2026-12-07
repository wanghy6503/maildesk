using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Custom;

/// <summary>自訂動作的相依注入註冊。</summary>
public static class AiCustomActionsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiCustomActionService"/>（<see cref="AiCustomActionService"/>，單一實例；已註冊過時不覆寫），
    /// 並確保閱讀的輸入建構已註冊（<see cref="AiReadingServiceCollectionExtensions.AddAiReadingActions"/>，重複呼叫不會重複登錄）。
    /// </summary>
    /// <remarks>
    /// 需要容器中已有：AI 閘道（<c>AddAiGateway</c>），以及閱讀的輸入建構需要的郵件儲存、文字服務與日誌。以範例資料執行時沒有閘道，不要呼叫。
    /// 自訂動作本身存在 AI 設定中（<see cref="IAiSettingsService"/>），不需要另外註冊。
    /// </remarks>
    public static IServiceCollection AddAiCustomActions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAiReadingActions();
        services.TryAddSingleton<IAiCustomActionService>(provider => new AiCustomActionService(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<AiReadingInputBuilder>(),
            provider.GetRequiredService<ILogger<AiCustomActionService>>()));
        return services;
    }
}
