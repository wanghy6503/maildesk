using MailDesk.Core.Ai.Custom;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Custom;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Ai.Custom;

/// <summary>把 AI 管理視窗的「自訂動作」分頁註冊進相依注入容器。</summary>
internal static class AiCustomActionsInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時，在 AI 管理視窗加入「自訂動作」分頁（排在「功能與預算」之後）。以範例資料啟動時沒有 AI 管理視窗，不登錄。
    /// 閱讀助手的動作清單另由閱讀助手的註冊取得 <see cref="IAiCustomActionService"/>，有註冊時就列出自訂動作。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：AI 管理視窗的服務（<c>AddAiInterface</c>）。<see cref="IAiCustomActionService"/>
    /// （基礎設施的 <c>AddAiCustomActions</c>）有註冊時分頁可以預覽將送出的內容，沒有時預覽的按鈕停用。
    /// </remarks>
    public static IServiceCollection AddAiCustomActionsInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.AddAiSettingsPage<AiCustomActionsPageViewModel, AiCustomActionsPageView>(
            (provider, context) => new AiCustomActionsPageViewModel(
                provider.GetRequiredService<AiSettingsServices>(),
                provider.GetService<IAiCustomActionService>(),
                context));
        return services;
    }
}
