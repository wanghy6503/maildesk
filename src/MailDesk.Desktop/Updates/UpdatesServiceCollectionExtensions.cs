using MailDesk.Core.Settings;
using MailDesk.Core.Updates;
using MailDesk.Desktop.Integration;
using MailDesk.Presentation.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Updates;

/// <summary>更新服務的登錄。</summary>
public static class UpdatesServiceCollectionExtensions
{
    /// <summary>
    /// 加入更新的檢查與套用。更新來源取自組件的中繼資料；沒有設定時服務仍然存在，
    /// 但 <see cref="IUpdateService.IsAvailable"/> 為 <see langword="false"/>，介面因此不顯示更新。
    /// 需要容器中已有目前程序的 <see cref="AppIdentity"/>：套用更新後以它的設定檔參數重新啟動，回到同一個設定檔；
    /// 以及設定的讀寫：自動檢查的偏好（<see cref="UpdatePreferences"/>）只有一個執行個體，「關於」頁的開關與自動檢查的排程共用它。
    /// </summary>
    public static IServiceCollection AddUpdates(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new UpdatePreferences(provider.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<IUpdateBackend>(provider => new VelopackUpdateBackend(
            UpdateFeed.ForCurrentApplication(),
            restartArguments: provider.GetRequiredService<AppIdentity>().ProfileArguments));
        services.AddSingleton<IUpdateService, UpdateService>();
        return services;
    }
}
