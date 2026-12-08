using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Calendar;

/// <summary>行事曆的命令綁定。</summary>
public static class CalendarCommands
{
    /// <summary>
    /// 綁定「前往行事曆」與行事曆作用域的命令（今天、上一段、下一段、四種檢視、重新整理）。從命令面板執行時行事曆可能不在顯示，
    /// 所以先切換到行事曆再執行。沒有行事曆（以範例資料啟動，沒有郵件資料庫）時以 <paramref name="showUnavailableReason"/> 說明原因，
    /// 命令仍有執行者。
    /// </summary>
    public static void Bind(CommandRegistry registry, CalendarViewModel? calendar, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.GoToCalendar, _ =>
        {
            if (calendar is null)
            {
                showUnavailableReason(CalendarStrings.Get("Unavailable"));
                return;
            }

            calendar.Open();
        });
        registry.Bind(CommandIds.CalendarToday, _ => Run(calendar => calendar.GoToday()));
        registry.Bind(CommandIds.CalendarPrevious, _ => Run(calendar => calendar.GoPrevious()));
        registry.Bind(CommandIds.CalendarNext, _ => Run(calendar => calendar.GoNext()));
        registry.Bind(CommandIds.CalendarViewDay, _ => Run(calendar => calendar.Mode = CalendarViewMode.Day));
        registry.Bind(CommandIds.CalendarViewWeek, _ => Run(calendar => calendar.Mode = CalendarViewMode.Week));
        registry.Bind(CommandIds.CalendarViewMonth, _ => Run(calendar => calendar.Mode = CalendarViewMode.Month));
        registry.Bind(CommandIds.CalendarViewAgenda, _ => Run(calendar => calendar.Mode = CalendarViewMode.Agenda));
        registry.Bind(CommandIds.CalendarRefresh, _ => Run(calendar => calendar.RefreshNow()));

        void Run(Action<CalendarViewModel> action)
        {
            if (calendar is null)
            {
                showUnavailableReason(CalendarStrings.Get("Unavailable"));
                return;
            }

            if (!calendar.IsCurrent)
            {
                calendar.Open();
            }

            action(calendar);
        }
    }
}
