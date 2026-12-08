using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>把閱讀窗格需要的服務註冊進相依注入容器。</summary>
public static class ReadingPaneServiceCollectionExtensions
{
    /// <summary>
    /// 註冊閱讀區的 ViewModel、它的命令綁定、遠端內容的放行清單（保存在設定檔），
    /// 以及附件寫到磁碟與交給系統開啟的實作。已註冊的實作保留；還沒有行事曆檢視的導覽時，邀請卡片的「在行事曆中檢視」不做任何事。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有讀取介面（<c>AddMailboxStorage</c> 或 <c>AddSampleMailbox</c>）、內容管線
    /// （<c>AddMessageRendering</c>）、<see cref="ProfileLayout"/>、設定與日誌。
    /// 下載服務（<c>IMessageContentService</c>）沒有註冊時（範例資料模式），按需下載與附件的動作不作用。
    /// </remarks>
    public static IServiceCollection AddReadingPane(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRemoteContentAllowList, SettingsRemoteContentAllowList>();
        services.TryAddSingleton<IAttachmentFiles>(provider => new WpfAttachmentFiles(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<ILogger<WpfAttachmentFiles>>()));
        services.TryAddSingleton<ICalendarOccurrenceNavigator, NoCalendarOccurrenceNavigator>();
        services.TryAddSingleton<ReadingViewModel>();
        return services;
    }
}
