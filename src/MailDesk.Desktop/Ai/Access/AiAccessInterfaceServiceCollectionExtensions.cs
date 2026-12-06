using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Ai.Access;

/// <summary>把 AI 管理視窗中存取相關的分頁（助手的信箱存取、MCP、稽核）註冊進相依注入容器。</summary>
internal static class AiAccessInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時，在 AI 管理視窗加入「助手的信箱存取」「MCP」與「稽核」三個分頁（依預留的識別碼排列）。以範例資料啟動時沒有 AI 管理視窗，不登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：AI 管理視窗的服務（<c>AddAiInterface</c>）、信箱存取政策與稽核（<c>AddMailboxAccess</c>）、
    /// MCP 伺服器的控制（<c>AddMcpServerControl</c>）、帳號與資料夾樹、剪貼簿與 <see cref="TimeProvider"/>。
    /// </remarks>
    public static IServiceCollection AddAiAccessInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.AddAiSettingsPage<AssistantAccessPageViewModel, AssistantAccessPageView>(
            (provider, context) => new AssistantAccessPageViewModel(provider.GetRequiredService<AiSettingsServices>(), GrantEditing(provider), context));
        services.AddAiSettingsPage<McpSettingsPageViewModel, McpSettingsPageView>(
            (provider, context) => new McpSettingsPageViewModel(
                provider.GetRequiredService<AiSettingsServices>(),
                new McpSettingsServices(provider.GetRequiredService<IMcpServerControl>(), GrantEditing(provider), provider.GetRequiredService<ITextClipboard>()),
                context));
        services.AddAiSettingsPage<AiAuditPageViewModel, AiAuditPageView>(
            (provider, context) => new AiAuditPageViewModel(
                provider.GetRequiredService<AiSettingsServices>(),
                new AiAuditServices(provider.GetRequiredService<IAiAccessAudit>(), provider.GetRequiredService<TimeProvider>()),
                context));
        return services;
    }

    /// <summary>授權編輯的服務；非預期的失敗與 AI 管理視窗的其他分頁一樣記錄。</summary>
    private static MailboxGrantEditorServices GrantEditing(IServiceProvider provider) =>
        new(
            provider.GetRequiredService<IMailboxAccessPolicy>(),
            provider.GetRequiredService<IMailboxGrantDefaults>(),
            provider.GetRequiredService<IMailboxDirectory>())
        {
            ReportFailure = provider.GetRequiredService<AiSettingsServices>().ReportFailure,
        };
}
