using System.Security.Cryptography;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Invites;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>由 MailDesk 寄出邀請（伺服器不代寄時）的相依注入註冊。</summary>
public static class CalendarInvitationsServiceCollectionExtensions
{
    /// <summary>
    /// 以 <see cref="CalendarInvitationPlanner"/> 取代預設不記錄任何邀請的規劃者（主旨與摘要使用當時的介面文化），
    /// 並註冊寄送服務（<see cref="CalendarInvitationSender"/>，也是 <see cref="ICalendarInvitations"/>，並登錄為主機服務：
    /// 啟動時處理上一次留下的記錄，之後每次記錄邀請與寫入確認時處理），以及提議新時間、接受與拒絕提議、移除被取消的事件
    /// （<see cref="InviteCalendarActionService"/>，也是 <see cref="ICalendarProposals"/> 與 <see cref="IInviteCalendarActions"/>）。
    /// 註冊的順序與 <c>AddCalendarSync</c>、<c>AddInvites</c> 無關。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（寫入者與讀取端）、寄件身分（<c>AddIdentityDirectory</c>）、草稿（<c>AddCompose</c> 或 <c>AddDraftStorage</c>）、
    /// 凍結（<c>AddSendFreezing</c>）、邀請（<c>AddInvites</c>）、行事曆的同步與編輯（<c>AddCalendarSync</c>）與日誌；
    /// 有 <see cref="ICalendarCancellations"/> 時卡片可以移除被取消的事件。有行事曆的儲存（<c>AddCalendarSync</c>）時記錄與確認之後立即處理；
    /// 有 <see cref="IRestoreHold"/> 時暫停期間不寄。以範例資料執行時不要呼叫。
    /// </remarks>
    public static IServiceCollection AddCalendarInvitations(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<ICalendarInvitationPlanner>(provider =>
            new CalendarInvitationPlanner(provider.GetRequiredService<TimeProvider>())));
        services.TryAddSingleton(provider => new CalendarInvitationSender(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IIdentityDirectory>(),
            provider.GetRequiredService<DraftStore>(),
            provider.GetRequiredService<ISendFreezer>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            RandomNumberGenerator.Fill,
            provider.GetRequiredService<ILogger<CalendarInvitationSender>>(),
            provider.GetService<CalendarStore>(),
            provider.GetService<IRestoreHold>()));
        services.TryAddSingleton<ICalendarInvitations>(provider => provider.GetRequiredService<CalendarInvitationSender>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CalendarInvitationSender>(provider => provider.GetRequiredService<CalendarInvitationSender>()));
        // 卡片上的動作要用邀請所在部分依宣告的字元集解碼的原文，只有郵件資料庫的實作（AddInvites 註冊的）有它
        services.TryAddSingleton(provider => new InviteCalendarActionService(
            (StorageMessageInvites)provider.GetRequiredService<IMessageInvites>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<CalendarStore>(),
            provider.GetRequiredService<ICalendarEditing>(),
            provider.GetRequiredService<CalendarInvitationSender>(),
            provider.GetRequiredService<TimeProvider>(),
            cancellations: provider.GetService<ICalendarCancellations>()));
        services.TryAddSingleton<IInviteCalendarActions>(provider => provider.GetRequiredService<InviteCalendarActionService>());
        services.TryAddSingleton<ICalendarProposals>(provider => provider.GetRequiredService<InviteCalendarActionService>());
        return services;
    }
}
