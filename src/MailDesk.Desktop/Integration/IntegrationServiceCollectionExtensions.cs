using MailDesk.Core.Integration;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Desktop.Startup;
using MailDesk.Presentation.Integration;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Integration;

internal static class IntegrationServiceCollectionExtensions
{
    /// <summary>
    /// Windows 整合的服務：程序的身分（<see cref="AppIdentity"/>）、這位使用者的登錄（<see cref="IUserRegistry"/>）、
    /// 預設郵件程式（<see cref="IDefaultMailProgram"/> 與設定中心的頁面）與重新啟動（<see cref="IApplicationRestart"/>）。
    /// 需要容器中已有 <see cref="StartupOptions"/> 與設定檔配置。
    /// </summary>
    public static IServiceCollection AddWindowsIntegration(this IServiceCollection services, AppIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(identity);
        services.AddSingleton(identity);
        services.AddSingleton<IUserRegistry>(_ => WindowsUserRegistry.ForProcess());
        services.AddSingleton(provider => new DefaultMailProgram(
            provider.GetRequiredService<IUserRegistry>(),
            identity,
            ShellLauncher.Open,
            provider.GetRequiredService<ILogger<DefaultMailProgram>>()));
        services.AddSingleton<IDefaultMailProgram>(provider => provider.GetRequiredService<DefaultMailProgram>());
        services.AddSingleton<IApplicationRestart, ApplicationRestart>();
        services.AddSettingsCenterPage<DefaultMailProgramPage, DefaultMailProgramPageView>(
            DefaultMailProgramPage.Descriptor,
            (provider, _) => new DefaultMailProgramPage(provider.GetRequiredService<IDefaultMailProgram>()));
        return services;
    }
}
