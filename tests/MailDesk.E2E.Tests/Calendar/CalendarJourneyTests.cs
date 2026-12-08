using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Calendar;

/// <summary>
/// 行事曆的旅程：以預先建立的行事曆資料（同步下來的兩個行事曆、今天的重疊事件、全天與重複的事件）開啟行事曆、切換四種檢視、
/// 選取事件開啟詳情、隱藏一個行事曆，並在每一步截圖供審查。只使用 UI Automation 的樣式（叫用、選取、切換），不送出鍵盤或滑鼠輸入；
/// 截圖只擷取受測視窗自己的內容。純鍵盤的旅程需要前景，另外寫成明確執行。
/// </summary>
public sealed class CalendarJourneyTests
{
    private const string NavRailCalendar = "MailDesk.NavRail.Calendar";
    private const string Calendar = "MailDesk.Calendar";
    private const string Event = "MailDesk.Calendar.Event";
    private const string ViewSwitch = "MailDesk.Calendar.ViewSwitch";
    private const string Details = "MailDesk.Calendar.Details";
    private const string DetailsTitle = "MailDesk.Calendar.Details.Title";
    private const string DetailsClose = "MailDesk.Calendar.Details.Close";
    private const string CalendarToggle = "MailDesk.Calendar.CalendarToggle";

    private const ushort Control = 0x11;
    private const ushort Alt = 0x12;
    private const ushort Digit2 = 0x32;
    private const ushort Digit3 = 0x33;
    private const ushort Digit4 = 0x34;
    private const ushort Left = 0x25;
    private const ushort Right = 0x27;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);

    private static AppLaunchOptions Options(AppTheme theme) => new()
    {
        Theme = theme,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
            CalendarSeed.Create(directory);
        },
    };

    [Fact]
    public void The_calendar_opens_switches_views_shows_details_and_hides_a_calendar()
    {
        using AppSession session = AppSession.Launch(Options(AppTheme.Light));
        var shell = new Shell(session);
        try
        {
            Open(session);
            Assert.Contains(CalendarSeed.DesignReview, EventNames(session));
            Assert.Contains(CalendarSeed.Budget, EventNames(session));
            Assert.Contains(CalendarSeed.Maintenance, EventNames(session));
            shell.Capture("calendar-e2e-week-light");

            ChooseView(session, "日", "MailDesk.Calendar.Grid");
            ChooseView(session, "月", "MailDesk.Calendar.Month");
            shell.Capture("calendar-e2e-month-light");
            ChooseView(session, "議程", "MailDesk.Calendar.Agenda");
            Assert.True(Wait.UntilTrue(() => EventNames(session).Contains(CalendarSeed.Holiday), Timeout), "The agenda does not list the all-day event: " + string.Join(" | ", EventNames(session)));
            shell.Capture("calendar-e2e-agenda-light");
            ChooseView(session, "週", "MailDesk.Calendar.Grid");

            // 按下事件：選取並開啟詳情（標題、地點的連結、主辦人與與會者）
            EventElement(session, CalendarSeed.DesignReview).Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(Details) && session.FindElement(DetailsTitle).Name == CalendarSeed.DesignReview, Timeout), "The details did not open.");
            string[] detailTexts = [.. session.FindElement(Details).FindAllDescendants().Select(element => element.Properties.Name.ValueOrDefault ?? string.Empty)];
            Assert.Contains(detailTexts, text => text.Contains("Lin Mei", StringComparison.Ordinal));
            Assert.Contains("https://meet.example.com/design", detailTexts);
            shell.Capture("calendar-e2e-details-light");

            // 重複的事件：詳情的重複摘要來自原文的規則
            EventElement(session, CalendarSeed.WeeklySync).Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.Calendar.Details.Recurrence", TimeSpan.FromMilliseconds(300))?.Name == "每週的星期一", Timeout),
                "The recurrence summary is not shown: " + session.TryFindElement("MailDesk.Calendar.Details.Recurrence", TimeSpan.FromMilliseconds(300))?.Name);

            session.FindElement(DetailsClose).Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => !shell.IsVisible(Details), Timeout), "The details did not close.");

            // 隱藏「團隊」：它的事件離開檢視，「工作」的事件留著
            AutomationElement team = session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId(CalendarToggle))
                .Single(element => element.Name.Contains(CalendarSeed.TeamCalendar, StringComparison.Ordinal));
            team.Patterns.Toggle.Pattern.Toggle();
            Assert.True(Wait.UntilTrue(() => !EventNames(session).Contains(CalendarSeed.Maintenance), Timeout), "The hidden calendar's event is still shown.");
            Assert.Contains(CalendarSeed.DesignReview, EventNames(session));
            Assert.Equal(ToggleState.Off, team.Patterns.Toggle.Pattern.ToggleState.Value);
            shell.Capture("calendar-e2e-hidden-light");

            // 回到郵件：清單回來，行事曆收起
            session.FindElement(ShellIds.NavRailMail).Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(ShellIds.ListPane) && !shell.IsVisible(Calendar), Timeout), "The mail list did not come back.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-journey");
            throw;
        }
    }

    [Fact]
    public void The_calendar_week_in_the_dark_theme_is_captured_for_review()
    {
        using AppSession session = AppSession.Launch(Options(AppTheme.Dark));
        var shell = new Shell(session);
        try
        {
            Open(session);
            shell.Capture("calendar-e2e-week-dark");
            EventElement(session, CalendarSeed.Budget).Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(Details), Timeout), "The details did not open.");
            shell.Capture("calendar-e2e-details-dark");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-dark");
            throw;
        }
    }

    /// <summary>
    /// 純鍵盤：Ctrl+2 前往行事曆，F6 到檢視，方向鍵在事件之間移動，Enter 開啟詳情，Esc 關閉；Ctrl+Alt+右方向鍵到下一段、
    /// Ctrl+Alt+3 月檢視、Ctrl+Alt+4 議程、Ctrl+Alt+2 回到週。需要前景與真正的鍵盤輸入，只在明確要求時執行。
    /// </summary>
    [Fact(Explicit = true)]
    public void The_calendar_is_used_by_keyboard_alone()
    {
        using AppSession session = AppSession.Launch(Options(AppTheme.Light));
        var shell = new Shell(session);
        try
        {
            session.FindElement(ShellIds.ListRows, Timeout);
            nint window = session.MainWindowHandle;
            if (!KeyboardInput.TryBringToForeground(window, ForegroundTimeout))
            {
                Assert.Skip("Not verified: the window under test could not be brought to the foreground.");
            }

            KeyboardInput.PressChord(window, Control, Digit2);
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(Calendar), Timeout), "Ctrl+2 did not open the calendar.");
            Assert.True(Wait.UntilTrue(() => EventNames(session).Length > 0, Timeout), "The calendar shows no events.");

            // 檢視算在清單區域：F6 直到焦點在某個事件或「今天」上
            for (int i = 0; i < 8 && FocusedId(session) is not (Event or "MailDesk.Calendar.Today"); i++)
            {
                KeyboardInput.Press(window, KeyboardInput.F6);
            }

            KeyboardInput.Press(window, KeyboardInput.Down);
            Assert.True(Wait.UntilTrue(() => FocusedId(session) == Event, Timeout), "The arrow key did not move to an event: " + FocusedId(session));
            string first = session.FocusedElement()!.Name;
            KeyboardInput.Press(window, KeyboardInput.Down);
            Assert.True(Wait.UntilTrue(() => session.FocusedElement()?.Name != first, Timeout), "The arrow key did not move to the next event.");

            KeyboardInput.Press(window, KeyboardInput.Enter);
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(Details), Timeout), "Enter did not open the details.");
            KeyboardInput.Press(window, KeyboardInput.Escape);
            Assert.True(Wait.UntilTrue(() => !shell.IsVisible(Details), Timeout), "Esc did not close the details.");

            string period = session.FindElement("MailDesk.Calendar.Period").Name;
            KeyboardInput.PressChord(window, Control, Alt, Right);
            Assert.True(Wait.UntilTrue(() => session.FindElement("MailDesk.Calendar.Period").Name != period, Timeout), "Ctrl+Alt+Right did not move to the next period.");
            KeyboardInput.PressChord(window, Control, Alt, Left);
            Assert.True(Wait.UntilTrue(() => session.FindElement("MailDesk.Calendar.Period").Name == period, Timeout), "Ctrl+Alt+Left did not come back.");

            KeyboardInput.PressChord(window, Control, Alt, Digit3);
            Assert.True(Wait.UntilTrue(() => shell.IsVisible("MailDesk.Calendar.Month"), Timeout), "Ctrl+Alt+3 did not show the month.");
            KeyboardInput.PressChord(window, Control, Alt, Digit4);
            Assert.True(Wait.UntilTrue(() => shell.IsVisible("MailDesk.Calendar.Agenda"), Timeout), "Ctrl+Alt+4 did not show the agenda.");
            KeyboardInput.PressChord(window, Control, Alt, Digit2);
            Assert.True(Wait.UntilTrue(() => shell.IsVisible("MailDesk.Calendar.Grid"), Timeout), "Ctrl+Alt+2 did not show the week.");

            // F6 走過左側窗格（導覽）與檢視（清單）
            HashSet<string> visited = [];
            for (int i = 0; i < 8; i++)
            {
                KeyboardInput.Press(window, KeyboardInput.F6);
                Shell.Settle();
                visited.Add(FocusedId(session));
            }

            Assert.Contains(visited, id => id is "MailDesk.Calendar.MiniDay" or "MailDesk.Calendar.MiniMonth.Previous");
            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-keyboard");
            throw;
        }
    }

    /// <summary>按導覽軌的「行事曆」，等檢視出現並列出事件。</summary>
    private static void Open(AppSession session)
    {
        session.FindElement(ShellIds.ListRows, Timeout);
        session.FindElement(NavRailCalendar, Timeout).Patterns.Invoke.Pattern.Invoke();
        session.FindElement(Calendar, Timeout);
        Assert.True(Wait.UntilTrue(() => EventNames(session).Length > 0, Timeout), "The calendar shows no events.");
    }

    private static void ChooseView(AppSession session, string name, string expectedId)
    {
        AutomationElement option = session.FindElement(ViewSwitch).FindAllChildren().Single(child => child.Name == name);
        option.Patterns.SelectionItem.Pattern.Select();
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(expectedId, TimeSpan.FromMilliseconds(300)) is { Properties.IsOffscreen.ValueOrDefault: false }, Timeout),
            $"The {name} view did not appear.");
    }

    private static string[] EventNames(AppSession session) =>
        [.. session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId(Event)).Select(element => element.Name.Split('，')[0])];

    private static AutomationElement EventElement(AppSession session, string title) =>
        session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId(Event)).First(element => element.Name.StartsWith(title + "，", StringComparison.Ordinal));

    private static string FocusedId(AppSession session) => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? string.Empty;
}
