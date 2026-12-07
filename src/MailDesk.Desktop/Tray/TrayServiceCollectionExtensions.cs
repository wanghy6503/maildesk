using MailDesk.Desktop.Integration;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Desktop.Startup;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Tray;

internal static class TrayServiceCollectionExtensions
{
    /// <summary>
    /// 系統匣、工作列與開機啟動的服務：共同的結束流程（<see cref="IApplicationShutdown"/>）、開機啟動的登錄
    /// （<see cref="IStartupOnLogin"/>）、系統匣的偏好與呈現模型、設定中心的頁面，以及承載它們的 <see cref="TrayShell"/>。
    /// 需要容器中已有設定的讀寫、外殼的命令與資料夾窗格，以及 <see cref="AppIdentity"/> 與 <see cref="IUserRegistry"/>。
    /// </summary>
    /// <remarks>
    /// 啟動路由同時是主視窗的操作介面（<see cref="ILaunchShell"/>），系統匣的「開啟 MailDesk」與左鍵按一下經由它顯示主視窗，
    /// 所以它也在這裡登錄；<see cref="LaunchRouting.Attach"/> 仍由啟動流程呼叫一次。
    /// </remarks>
    public static IServiceCollection AddTrayAndStartup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ApplicationShutdown>();
        services.AddSingleton<IApplicationShutdown>(provider => provider.GetRequiredService<ApplicationShutdown>());
        services.AddSingleton(provider => new StartupOnLoginRegistration(
            provider.GetRequiredService<IUserRegistry>(),
            provider.GetRequiredService<AppIdentity>(),
            provider.GetRequiredService<ILogger<StartupOnLoginRegistration>>()));
        services.AddSingleton<IStartupOnLogin>(provider => provider.GetRequiredService<StartupOnLoginRegistration>());
        services.AddSingleton<LaunchRouting>();
        services.AddSingleton<ILaunchShell>(provider => provider.GetRequiredService<LaunchRouting>());
        services.AddSingleton<TraySettingsService>();
        services.AddSingleton<IInboxUnreadCount>(provider =>
            new FolderTreeInboxUnreadCount(provider.GetRequiredService<FolderTreeViewModel>()));
        services.AddSingleton<TrayViewModel>();
        services.AddSingleton<TrayShell>();
        services.AddSettingsCenterPage<TrayAndStartupPage, TrayAndStartupPageView>(
            TrayAndStartupPage.Descriptor,
            (provider, _) => new TrayAndStartupPage(
                provider.GetRequiredService<TraySettingsService>(),
                provider.GetRequiredService<IStartupOnLogin>()));
        return services;
    }
}
