using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>把設定中心的視窗與它內建的頁面註冊進相依注入容器。</summary>
internal static class SettingsCenterInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ISettingsCenterLauncher"/>（範例資料也註冊：「設定」命令一律可用）與設定中心內建的頁面。
    /// 其他功能的頁面由各自的註冊方法以 <c>AddSettingsCenterPage</c> 加入；開啟設定中心時才列舉。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）與日誌；開啟設定中心時才取得它們。
    /// </remarks>
    public static IServiceCollection AddSettingsCenter(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(provider => new SettingsCenterShell(provider, provider.GetRequiredService<ILogger<SettingsCenterShell>>()));
        services.AddSingleton<ISettingsCenterLauncher>(provider => provider.GetRequiredService<SettingsCenterShell>());
        return services;
    }
}
