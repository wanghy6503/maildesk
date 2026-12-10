using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Calendar.Editing;

/// <summary>把事件編輯器註冊進相依注入容器。</summary>
internal static partial class CalendarEditorServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="CalendarEventEditorFactory"/>（單一實例）。容器中必須已有事件的編輯服務（<see cref="ICalendarEditing"/>）、
    /// 時區（<c>AddCalendarTimeZones</c>）、收件者的自動完成、主視窗的確認對話框與短暫通知；有通訊錄時來賓的自動完成列出群組。
    /// 編輯器第一次建立時才取得介面服務，所以主機服務不會提前建立它們。
    /// 容器中沒有事件的編輯服務時（例如以範例資料啟動）解析為 <see langword="null"/>，行事曆只能檢視。
    /// </summary>
    /// <param name="services">容器。</param>
    /// <param name="proposeNewTime">來賓的「提議新時間」；沒有時編輯器不提供這個入口。</param>
    public static IServiceCollection AddCalendarEditorInterface(this IServiceCollection services, Func<IServiceProvider, Func<EditableCalendarEvent, Task>?>? proposeNewTime = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider =>
        {
            if (provider.GetService<ICalendarEditing>() is not { } editing)
            {
                return null!;
            }

            ILogger<CalendarEventEditorFactory> logger = provider.GetRequiredService<ILogger<CalendarEventEditorFactory>>();
            ToastService toasts = provider.GetRequiredService<ToastService>();
            return new CalendarEventEditorFactory(new CalendarEditorServices(
                editing,
                provider.GetRequiredService<ICalendarTimeZones>(),
                provider.GetRequiredService<IRecipientSuggestions>(),
                provider.GetRequiredService<ConfirmationService>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System)
            {
                Groups = provider.GetService<IContactGroupDirectory>(),
                ProposeNewTime = proposeNewTime?.Invoke(provider),
                ShowNotice = message => toasts.Show(new Toast(message)),
                ReportFailure = exception => EditorFailed(logger, exception),
            });
        });
        return services;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Saving or deleting a calendar event in the editor failed unexpectedly")]
    private static partial void EditorFailed(ILogger logger, Exception exception);
}
