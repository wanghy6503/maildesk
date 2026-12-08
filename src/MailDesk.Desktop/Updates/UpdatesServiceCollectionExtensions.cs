using MailDesk.Core.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Updates;

/// <summary>更新服務的登錄。</summary>
public static class UpdatesServiceCollectionExtensions
{
    /// <summary>
    /// 加入更新的檢查與套用。更新來源取自組件的中繼資料；沒有設定時服務仍然存在，
    /// 但 <see cref="IUpdateService.IsAvailable"/> 為 <see langword="false"/>，介面因此不顯示更新。
    /// </summary>
    public static IServiceCollection AddUpdates(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IUpdateBackend>(_ => new VelopackUpdateBackend(UpdateFeed.ForCurrentApplication()));
        services.AddSingleton<IUpdateService, UpdateService>();
        return services;
    }
}
