using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Desktop.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Calendar;

/// <summary>把行事曆的檢視註冊進相依注入容器。</summary>
internal static partial class CalendarServiceCollectionExtensions
{
    /// <summary>註冊 <see cref="CalendarViewModel"/>、事件詳情的來源與「在行事曆中顯示某一次發生」的入口。</summary>
    /// <remarks>
    /// 行事曆的同步與展開（<c>AddCalendarSync</c>、<c>AddCalendarExpansion</c>）在容器中時才有行事曆；以範例資料啟動時沒有郵件資料庫，
    /// <see cref="CalendarViewModel"/> 解析為 <see langword="null"/>，導覽軌不顯示行事曆。容器中必須另有工作脈絡、帳號清單、短暫通知、
    /// 連結的確認與介面執行緒的同步內容；有設定中心時，沒有開啟行事曆同步的帳號的提示可以開啟帳號設定；有事件編輯器時可以新增與編輯事件；
    /// 有事件的編輯服務、時區與確認對話框時可以拖曳、以鍵盤移動與刪除事件；有行事曆的復原堆疊時可以復原與重做。
    /// </remarks>
    public static IServiceCollection AddCalendarInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ICalendarEventDetailsSource>(provider => new CalendarEventDetailsSource(
            provider.GetRequiredService<CalendarStore>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton(provider =>
        {
            if (provider.GetService<ICalendarOccurrenceQuery>() is not { } occurrences)
            {
                return null!;
            }

            ILogger<CalendarViewModel> logger = provider.GetRequiredService<ILogger<CalendarViewModel>>();
            LinkConfirmation links = provider.GetRequiredService<LinkConfirmation>();
            ToastService toasts = provider.GetRequiredService<ToastService>();
            ISettingsCenterLauncher? settingsCenter = provider.GetService<ISettingsCenterLauncher>();
            return new CalendarViewModel(new CalendarServices(
                occurrences,
                provider.GetRequiredService<ICalendarDirectory>(),
                provider.GetRequiredService<ICalendarDisplaySettings>(),
                provider.GetRequiredService<ICalendarSync>(),
                provider.GetRequiredService<ICalendarEventDetailsSource>(),
                provider.GetRequiredService<IMailboxDirectory>(),
                provider.GetRequiredService<WorkspaceContext>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetRequiredService<SynchronizationContext>())
            {
                OpenLink = address => links.HandleAsync(new LinkRequest(address, IsUserInitiated: true)),
                OpenAccountSettings = settingsCenter is null ? null : account => settingsCenter.Open(AccountsSettingsPage.PageId, AccountsSettingsPage.ItemFor(account)),
                Editor = provider.GetService<CalendarEventEditorFactory>(),
                ProposeNewTime = CalendarProposalServiceCollectionExtensions.ProposeNewTime(provider),

                // 拖曳與鍵盤的移動、刪除與復原：沒有事件的編輯服務（或時區、復原堆疊）時那些動作不可用，行事曆仍可以檢視
                Editing = provider.GetService<ICalendarEditing>(),
                TimeZones = provider.GetService<ICalendarTimeZones>(),
                Undo = provider.GetService<ICalendarUndo>(),
                Confirmations = provider.GetService<ConfirmationService>(),
                ShowToast = toasts.Show,
                ShowNotice = message => toasts.Show(new Toast(message)),
                ReportFailure = exception => CalendarWorkFailed(logger, exception),
            });
        });

        // 「在行事曆中顯示某一次發生」（邀請卡片的「在行事曆中檢視」與衝突的標題）：在任何視窗呼叫都切換主視窗到行事曆；
        // 沒有行事曆（以範例資料啟動）時不做任何事。後登錄的取代先前登錄的空實作
        services.AddSingleton<ICalendarOccurrenceNavigator>(provider => new CalendarNavigator(() => provider.GetService<CalendarViewModel>()));
        return services;
    }

    /// <summary>行事曆的導覽：在使用時才取得行事曆（它與主視窗一起建立），沒有時不做任何事。</summary>
    private sealed class CalendarNavigator(Func<CalendarViewModel?> calendar) : ICalendarOccurrenceNavigator
    {
        public void ShowOccurrence(CalendarOccurrenceTarget target) => calendar()?.ShowOccurrence(target);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the calendar or running a calendar action failed unexpectedly")]
    private static partial void CalendarWorkFailed(ILogger logger, Exception exception);
}
