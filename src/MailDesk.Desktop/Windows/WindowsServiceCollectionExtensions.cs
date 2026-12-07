using MailDesk.Core.Settings;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Windows;

/// <summary>把主視窗以外的視窗共用的位置記憶與焦點返回註冊進相依注入容器。</summary>
public static class WindowsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SecondaryWindows"/>（單一實例）。容器中必須另有 <see cref="ISettingsStore"/>；
    /// <see cref="IApplicationShutdown"/> 是選用的，有的話結束中關閉的視窗不搬動焦點。
    /// </summary>
    public static IServiceCollection AddSecondaryWindows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new SecondaryWindows(
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetService<IApplicationShutdown>()));
        return services;
    }
}
