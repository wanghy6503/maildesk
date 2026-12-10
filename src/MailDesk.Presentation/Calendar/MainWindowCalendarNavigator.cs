using MailDesk.Presentation.Launch;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 從任何視窗「在行事曆中顯示某一次發生」：行事曆在主視窗中，所以先把主視窗帶到前面（例如從獨立閱讀視窗按下時，
/// 使用者才看得到結果），再切換到行事曆並選取那一次。
/// </summary>
/// <remarks>
/// 行事曆與主視窗的操作在使用時才取得（它們與主視窗一起建立）。沒有行事曆時（以範例資料啟動）不做任何事，也不啟用主視窗。
/// 只能在介面執行緒上呼叫。
/// </remarks>
/// <param name="calendar">主視窗的行事曆；沒有時為 <see langword="null"/>。</param>
/// <param name="mainWindow">主視窗的操作；還沒有時為 <see langword="null"/>，這時只切換行事曆。</param>
public sealed class MainWindowCalendarNavigator(Func<ICalendarOccurrenceNavigator?> calendar, Func<ILaunchShell?> mainWindow) : ICalendarOccurrenceNavigator
{
    /// <inheritdoc/>
    public void ShowOccurrence(CalendarOccurrenceTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (calendar() is not { } navigator)
        {
            return;
        }

        mainWindow()?.BringMainWindowToFront();
        navigator.ShowOccurrence(target);
    }
}
