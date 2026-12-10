using System.Windows;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Desktop.Calendar.Editing;

/// <summary>提議新時間的對話框與入口的相依注入註冊。</summary>
internal static class CalendarProposalServiceCollectionExtensions
{
    /// <summary>
    /// 註冊提議新時間的對話框（<see cref="ICalendarProposalDialog"/>，強制回應的視窗；邀請卡片與行事曆共用）。
    /// 對話框在第一次使用時才建立視窗，所以主機服務不會提前建立介面元件。
    /// </summary>
    public static IServiceCollection AddCalendarProposalInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICalendarProposalDialog>(provider => new CalendarProposalDialog(provider.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }

    /// <summary>
    /// 事件編輯器與詳情的「提議新時間」：以對話框選擇時間，送出時寄給主辦人並以短暫通知說明結果。
    /// 容器中沒有提議的服務（例如以範例資料啟動）時為 <see langword="null"/>，不提供這個入口。
    /// </summary>
    public static Func<EditableCalendarEvent, Task>? ProposeNewTime(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.GetService<ICalendarProposals>() is not { } proposals)
        {
            return null;
        }

        ICalendarProposalDialog dialog = provider.GetRequiredService<ICalendarProposalDialog>();
        ToastService toasts = provider.GetRequiredService<ToastService>();
        return async target =>
        {
            if (await dialog.AskAsync(new CalendarProposalRequest(target.Fields.Summary, target.Fields.Start, target.Fields.End)) is not { } proposal)
            {
                return;
            }

            CalendarProposalOutcome outcome = await proposals.ProposeAsync(target.Resource, target.Occurrence, proposal);
            toasts.Show(new Toast(CalendarEditingStrings.Get("Proposal.Result." + outcome)));
        };
    }

    /// <summary>
    /// 以強制回應的視窗顯示提議新時間：擁有者是目前作用中的視窗（邀請卡片可能在獨立閱讀視窗中），沒有時是主視窗。
    /// Esc、取消與關閉視窗都是取消；視窗關閉之後才返回。
    /// </summary>
    private sealed class CalendarProposalDialog(TimeProvider time) : ICalendarProposalDialog
    {
        public Task<CalendarProposal?> AskAsync(CalendarProposalRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var proposal = new CalendarProposalViewModel(request, time.LocalTimeZone);
            Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
            var window = new Window
            {
                Content = new CalendarProposalView { DataContext = proposal },
                Title = proposal.Title,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
            };
            window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Md.Brush.Surface.Content");
            if (owner is { IsLoaded: true })
            {
                window.Owner = owner;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            proposal.CloseRequested += (_, _) => window.Close();
            window.Closed += (_, _) => proposal.Closed();
            window.ShowDialog();
            return proposal.Completion;
        }
    }
}
