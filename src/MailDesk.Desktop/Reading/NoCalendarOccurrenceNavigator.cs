using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 還沒有行事曆檢視時的導覽：不做任何事。行事曆檢視登錄它自己的 <see cref="ICalendarOccurrenceNavigator"/> 之後取代這一個。
/// </summary>
internal sealed class NoCalendarOccurrenceNavigator : ICalendarOccurrenceNavigator
{
    public void ShowOccurrence(CalendarOccurrenceTarget target)
    {
    }
}
