using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Mcp;

/// <summary>MCP 伺服器的相依注入註冊。</summary>
public static class McpServerServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IMcpServerControl"/>（<see cref="McpServerControl"/> 的單一實例，同時是主機服務：主機啟動時依保存的設定在背景開始監聽，
    /// 預設關閉；主機停止時停止並結束所有工作階段），以及權杖的機密參照來源（啟動時的機密清理因此不刪除權杖）。重複呼叫不會重複登錄。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有：設定（<see cref="ISettingsStore"/>）、機密儲存（<see cref="ISecretStore"/>）、信箱工具（<c>AddMailboxAccess</c>）、
    /// 設定檔配置（<see cref="ProfileLayout"/>）與日誌。外部用戶端的命令列使用目前程序的執行檔路徑。以範例資料執行時不要呼叫。
    /// 容器中有還原後的暫停（<see cref="IRestoreHold"/>；同步、寄送與規則的註冊方法都會登錄它）時，暫停中伺服器不監聽。
    /// 伺服器本身不需要郵件資料庫，所以這裡不登錄暫停（它要讀取郵件資料庫）。
    /// </remarks>
    public static IServiceCollection AddMcpServerControl(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(McpServerControl)))
        {
            return services;
        }

        services.AddSingleton(provider => new McpServerControl(
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<IMailboxTools>(),
            provider.GetRequiredService<ProfileLayout>().Root,
            Environment.ProcessPath ?? "MailDesk.exe",
            provider.GetRequiredService<ILoggerFactory>(),
            restoreHold: provider.GetService<IRestoreHold>()));
        services.TryAddSingleton<IMcpServerControl>(provider => provider.GetRequiredService<McpServerControl>());
        services.AddHostedService(provider => provider.GetRequiredService<McpServerControl>());
        services.AddSingleton<ISecretReferenceSource>(provider => new McpServerSecretSource(provider.GetRequiredService<ISettingsStore>()));
        return services;
    }
}
