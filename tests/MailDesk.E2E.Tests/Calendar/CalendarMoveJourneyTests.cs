using System.Drawing;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Calendar;

/// <summary>
/// 行事曆的移動：以滑鼠在月檢視拖曳一個全天事件到隔天、拖曳中按 Esc 取消（詳情開著也只取消拖曳），以及以鍵盤移動並復原與重做。
/// 需要事件的編輯服務與復原堆疊（容器中有它們時才可以移動），也需要前景與真正的滑鼠和鍵盤輸入，只在明確要求時、使用者在場時執行。
/// </summary>
public sealed class CalendarMoveJourneyTests
{
    private const string Event = "MailDesk.Calendar.Event";
    private const string Details = "MailDesk.Calendar.Details";
    private const string DetailsTime = "MailDesk.Calendar.Details.Time";
    private const string ViewSwitch = "MailDesk.Calendar.ViewSwitch";

    private const ushort Alt = 0x12;
    private const ushort Control = 0x11;
    private const ushort Y = 0x59;
    private const ushort Left = 0x25;
    private const ushort Right = 0x27;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-TW");

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
            CalendarSeed.Create(directory);
        },
    };

    /// <summary>月檢視中把「年終假期」（明天起兩天）從明天的格子拖到後天的格子：事件移到後天起的兩天，詳情的時間跟著改變。</summary>
    [Fact(Explicit = true)]
    public void An_all_day_event_is_dragged_to_the_next_day_with_the_mouse()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            nint window = Open(session);
            AutomationElement option = session.FindElement(ViewSwitch).FindAllChildren().Single(child => child.Name == "月");
            option.Patterns.SelectionItem.Pattern.Select();
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("MailDesk.Calendar.Month", TimeSpan.FromMilliseconds(300)) is { Properties.IsOffscreen.ValueOrDefault: false }, Timeout), "The month did not appear.");

            DateTime tomorrow = DateTime.Today.AddDays(1);
            AutomationElement holiday = Events(session, CalendarSeed.Holiday).First();
            AutomationElement? target = session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.Calendar.MonthDay"))
                .FirstOrDefault(day => day.Name.StartsWith(tomorrow.AddDays(1).ToString("D", Chinese), StringComparison.Ordinal));
            if (target is null)
            {
                Assert.Skip("Not verified: the day after tomorrow is not in this month grid.");
            }

            Rectangle day = target.BoundingRectangle;
            MouseInput.Drag(window, MouseInput.Center(holiday.BoundingRectangle), new Point(day.Left + (day.Width / 2), day.Bottom + 30), TimeSpan.FromMilliseconds(300));

            string expected = tomorrow.AddDays(1).ToString("D", Chinese);
            Assert.True(
                Wait.UntilTrue(() => OpenDetails(session, CalendarSeed.Holiday) is { } time && time.StartsWith(expected, StringComparison.Ordinal), Timeout),
                "The holiday did not move to the day after tomorrow: " + OpenDetails(session, CalendarSeed.Holiday));
            shell.Capture("calendar-e2e-dragged-month");
            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-drag");
            throw;
        }
    }

    /// <summary>詳情開著時拖曳「專注時間」並在拖曳中按 Esc：只取消拖曳（事件留在原位），詳情仍開著。</summary>
    [Fact(Explicit = true)]
    public void Escape_during_a_drag_cancels_only_the_drag()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            nint window = Open(session);
            AutomationElement focus = Events(session, CalendarSeed.FocusTime).First();
            if (focus.Properties.IsOffscreen.ValueOrDefault)
            {
                Assert.Skip("Not verified: the event is scrolled out of view.");
            }

            string before = focus.Name;
            focus.Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => shell.IsVisible(Details), Timeout), "The details did not open.");

            Point center = MouseInput.Center(focus.BoundingRectangle);
            MouseInput.Press(window, center, () =>
            {
                MouseInput.MoveTo(window, new Point(center.X, center.Y + 12), steps: 4);
                MouseInput.MoveTo(window, new Point(center.X, center.Y + 100), steps: 10);
                Thread.Sleep(200);
                KeyboardInput.Press(window, KeyboardInput.Escape);
                Thread.Sleep(200);
            });

            Shell.Settle();
            Assert.True(shell.IsVisible(Details), "Esc closed the details instead of cancelling the drag.");
            Assert.Equal(before, Events(session, CalendarSeed.FocusTime).First().Name);
            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-drag-escape");
            throw;
        }
    }

    /// <summary>以鍵盤選取「專注時間」，Alt+Down 延後 15 分鐘，Ctrl+Z 復原回到原來的時間，Ctrl+Y 重做。</summary>
    [Fact(Explicit = true)]
    public void An_event_is_moved_by_keyboard_and_the_move_is_undone_and_redone()
    {
        using AppSession session = AppSession.Launch(Options());
        try
        {
            nint window = Open(session);
            string original = DateTime.Today.AddHours(16).ToString("t", Chinese);
            string moved = DateTime.Today.AddHours(16.25).ToString("t", Chinese);

            // F6 到檢視，方向鍵選到「專注時間」
            for (int i = 0; i < 8 && FocusedId(session) is not (Event or "MailDesk.Calendar.Today"); i++)
            {
                KeyboardInput.Press(window, KeyboardInput.F6);
            }

            for (int i = 0; i < 20 && session.FocusedElement()?.Name.StartsWith(CalendarSeed.FocusTime + "，", StringComparison.Ordinal) != true; i++)
            {
                KeyboardInput.Press(window, KeyboardInput.Down);
                Shell.Settle();
            }

            Assert.StartsWith(CalendarSeed.FocusTime + "，", session.FocusedElement()?.Name ?? string.Empty, StringComparison.Ordinal);

            KeyboardInput.PressChord(window, Alt, KeyboardInput.Down);
            Assert.True(Wait.UntilTrue(() => Events(session, CalendarSeed.FocusTime).First().Name.Contains(moved, StringComparison.Ordinal), Timeout), "Alt+Down did not move the event 15 minutes later.");

            KeyboardInput.PressChord(window, Control, KeyboardInput.Z);
            Assert.True(Wait.UntilTrue(() => Events(session, CalendarSeed.FocusTime).First().Name.Contains(original, StringComparison.Ordinal), Timeout), "Ctrl+Z did not undo the move.");

            KeyboardInput.PressChord(window, Control, Y);
            Assert.True(Wait.UntilTrue(() => Events(session, CalendarSeed.FocusTime).First().Name.Contains(moved, StringComparison.Ordinal), Timeout), "Ctrl+Y did not redo the move.");

            // 以天移動之後事件換到另一天的元素，焦點跟著它，下一個按鍵仍作用在同一個事件
            KeyboardInput.PressChord(window, Alt, Right);
            Assert.True(Wait.UntilTrue(() => session.FocusedElement()?.Name.StartsWith(CalendarSeed.FocusTime + "，", StringComparison.Ordinal) == true, Timeout), "The focus did not follow the event to the next day.");
            KeyboardInput.PressChord(window, Alt, Left);
            Assert.True(Wait.UntilTrue(() => session.FocusedElement()?.Name.StartsWith(CalendarSeed.FocusTime + "，", StringComparison.Ordinal) == true, Timeout), "The focus did not follow the event back.");
            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("calendar-keyboard-move");
            throw;
        }
    }

    /// <summary>前往行事曆、等事件出現，把受測視窗帶到前景（帶不到時標為無法驗證）。</summary>
    private static nint Open(AppSession session)
    {
        session.FindElement(ShellIds.ListRows, Timeout);
        session.FindElement("MailDesk.NavRail.Calendar", Timeout).Patterns.Invoke.Pattern.Invoke();
        session.FindElement("MailDesk.Calendar", Timeout);
        Assert.True(Wait.UntilTrue(() => Events(session, CalendarSeed.FocusTime).Length > 0, Timeout), "The calendar shows no events.");
        nint window = session.MainWindowHandle;
        if (!KeyboardInput.TryBringToForeground(window, ForegroundTimeout))
        {
            Assert.Skip("Not verified: the window under test could not be brought to the foreground.");
        }

        return window;
    }

    private static AutomationElement[] Events(AppSession session, string title) =>
        [.. session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId(Event)).Where(element => element.Name.StartsWith(title + "，", StringComparison.Ordinal))];

    /// <summary>按下事件開啟詳情，傳回詳情的時間；事件不在畫面上時為 <see langword="null"/>。</summary>
    private static string? OpenDetails(AppSession session, string title)
    {
        if (Events(session, title).FirstOrDefault() is not { } element)
        {
            return null;
        }

        element.Patterns.Invoke.Pattern.Invoke();
        return session.TryFindElement(DetailsTime, TimeSpan.FromSeconds(2))?.Name;
    }

    private static string FocusedId(AppSession session) => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? string.Empty;
}
