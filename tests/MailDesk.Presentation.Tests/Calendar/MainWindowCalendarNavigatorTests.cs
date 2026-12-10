using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Launch;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 從任何視窗在行事曆中顯示某一次發生：先把主視窗帶到前面再切換到行事曆；沒有行事曆時什麼都不做（不啟用主視窗），
/// 還沒有主視窗的操作時只切換行事曆。
/// </summary>
public sealed class MainWindowCalendarNavigatorTests
{
    private static readonly CalendarOccurrenceTarget Target = new(new CalendarId(1), new CalendarResourceId(2), null, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.FromHours(8)));

    private readonly List<string> _calls = [];

    [Fact]
    public void The_main_window_comes_to_the_front_before_the_calendar_shows_the_occurrence()
    {
        var navigator = new MainWindowCalendarNavigator(() => new RecordingCalendar(_calls), () => new RecordingShell(_calls));

        navigator.ShowOccurrence(Target);

        Assert.Equal(["front", "show 2"], _calls);
    }

    [Fact]
    public void Without_a_calendar_nothing_happens_and_the_main_window_is_not_activated()
    {
        var navigator = new MainWindowCalendarNavigator(() => null, () => new RecordingShell(_calls));

        navigator.ShowOccurrence(Target);

        Assert.Empty(_calls);
    }

    [Fact]
    public void Without_the_main_window_operations_the_calendar_still_switches()
    {
        var navigator = new MainWindowCalendarNavigator(() => new RecordingCalendar(_calls), () => null);

        navigator.ShowOccurrence(Target);

        Assert.Equal(["show 2"], _calls);
    }

    private sealed class RecordingCalendar(List<string> calls) : ICalendarOccurrenceNavigator
    {
        public void ShowOccurrence(CalendarOccurrenceTarget target) => calls.Add("show " + target.Resource.Value);
    }

    private sealed class RecordingShell(List<string> calls) : ILaunchShell
    {
        public void BringMainWindowToFront() => calls.Add("front");

        public void OpenAccountWizard() => calls.Add("wizard");
    }
}
