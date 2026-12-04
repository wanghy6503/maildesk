using System.Drawing;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 獨立閱讀視窗：從閱讀窗格標頭的「在新視窗中開啟」開啟、同一個討論串只有一個視窗、關閉後焦點回到清單中的該討論串，
/// 深色主題下沒有指定顏色的 HTML 郵件以主題的顏色顯示，以及關閉主視窗時一併關閉獨立閱讀視窗。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的叫用與視窗樣式，不送出作業系統層級的鍵盤或滑鼠輸入，也不把視窗帶到前景；
/// 截圖只擷取受測視窗自己的畫面。產品開啟或帶到前面時自己要求作用中，是產品的行為。
/// </remarks>
public sealed class StandaloneReaderTests
{
    private const string ReaderWindowId = "MailDesk.ReaderWindow";
    private const string ReaderSubjectId = "MailDesk.ReaderWindow.Subject";
    private const string ReaderPageId = "MailDesk.ReaderWindow.Page";
    private const string OpenInNewWindow = "reading.openInNewWindow";
    private const string HtmlText = "附上首頁的視覺方向，完整說明在附件中。";

    [Fact]
    public void A_thread_opens_once_in_its_own_window_and_closing_it_returns_focus_to_the_thread_in_the_list()
    {
        using AppSession session = Launch(AppTheme.Light);
        var shell = new Shell(session);
        string? notVerified = null;
        try
        {
            OpenThread(shell);
            InvokeOpenInNewWindow(session);
            AutomationElement window = WaitForReaderWindow(session);

            string light = shell.Capture("standalone-light", ReaderWindowId);
            TestContext.Current.TestOutputHelper?.WriteLine("light theme: " + light);

            // 再開一次同一個討論串：仍然只有一個視窗
            InvokeOpenInNewWindow(session);
            Shell.Settle();
            Assert.Single(ReaderWindows(session));

            window.Patterns.Window.Pattern.Close();
            Assert.True(
                Wait.UntilTrue(() => ReaderWindows(session).Length == 0, TimeSpan.FromSeconds(10)),
                "The standalone reading window did not close.");
            Shell.Settle();

            // 焦點以 UI Automation 的焦點元素判斷；受測程式不在前景時系統的焦點在別的程式，無法驗證
            AutomationElement? focused = session.FocusedElement();
            if (focused is null || focused.Properties.ProcessId.ValueOrDefault != session.ProcessId)
            {
                notVerified = "MailDesk is not the foreground application, so the system keyboard focus is elsewhere; the focus return was not verified.";
            }
            else
            {
                Assert.Equal("List", shell.FocusedRegion());
                Assert.Equal(shell.Row(0), session.AncestorsOf(focused).FirstOrDefault(node => node.Properties.ClassName.ValueOrDefault == "MailRow"));
            }

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("standalone-reader");
            throw;
        }

        if (notVerified is not null)
        {
            Assert.Skip($"Not verified: {notVerified}");
        }
    }

    [Fact]
    public void In_the_dark_theme_mail_without_colours_follows_the_theme_and_closing_the_main_window_closes_the_reader_window()
    {
        using AppSession session = Launch(AppTheme.Dark);
        var shell = new Shell(session);
        try
        {
            OpenThread(shell);
            string pane = shell.Capture("reading-pane-dark", ShellIds.ReadingPage);
            InvokeOpenInNewWindow(session);
            WaitForReaderWindow(session);

            string standalone = shell.Capture("standalone-dark", ReaderWindowId);
            string standalonePage = shell.Capture("standalone-dark-page", ReaderPageId);
            TestContext.Current.TestOutputHelper?.WriteLine("dark theme: " + standalone);

            // 沒有指定任何顏色的 HTML 郵件以主題的顏色顯示，不放在白色紙面上：閱讀區中幾乎沒有接近白色的像素
            AssertMostlyNotWhite(pane);
            AssertMostlyNotWhite(standalonePage);

            // 主視窗關閉時一併關閉獨立閱讀視窗，程式正常結束
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("standalone-reader-dark");
            throw;
        }
    }

    private static AppSession Launch(AppTheme theme) => AppSession.Launch(new AppLaunchOptions
    {
        Theme = theme,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
            ReadingMailbox.Create(directory);
        },
    });

    /// <summary>選取唯一的討論串，並等到閱讀頁顯示那封 HTML 郵件。</summary>
    private static void OpenThread(Shell shell)
    {
        shell.SelectRow(0);
        AutomationElement subject = shell.WaitForThread();
        Assert.Equal(ReadingMailbox.Subject, subject.Name);
        AutomationElement page = shell.Session.FindElement(ShellIds.ReadingPage);
        Assert.True(
            Wait.UntilTrue(() => Find(page, HtmlText) is not null, TimeSpan.FromSeconds(20)),
            "The reading page did not show the HTML message.");
        Shell.Settle();
    }

    /// <summary>叫用閱讀窗格標頭的「在新視窗中開啟」。</summary>
    private static void InvokeOpenInNewWindow(AppSession session)
    {
        AutomationElement? button = Wait.Until(
            () => session.FindElement(ShellIds.ReadingPane).FindFirstDescendant(condition => condition.ByAutomationId(OpenInNewWindow)),
            TimeSpan.FromSeconds(10));
        Assert.True(button is not null, "The reading pane header has no 'open in new window' button.");
        button!.Patterns.Invoke.Pattern.Invoke();
    }

    /// <summary>等到獨立閱讀視窗出現、標頭是討論串的主旨，而且閱讀頁顯示那封 HTML 郵件。</summary>
    private static AutomationElement WaitForReaderWindow(AppSession session)
    {
        AutomationElement? window = Wait.Until(() => ReaderWindows(session).FirstOrDefault(), TimeSpan.FromSeconds(20));
        Assert.True(window is not null, "No standalone reading window appeared.");
        Assert.Single(ReaderWindows(session));

        AutomationElement subject = session.FindElement(ReaderSubjectId);
        Assert.True(
            Wait.UntilTrue(() => subject.Name == ReadingMailbox.Subject, TimeSpan.FromSeconds(10)),
            "The standalone reading window does not show the thread's subject.");

        AutomationElement page = session.FindElement(ReaderPageId);
        Assert.True(
            Wait.UntilTrue(() => Find(page, HtmlText) is not null, TimeSpan.FromSeconds(20)),
            "The standalone reading window did not show the HTML message.");
        Shell.Settle();
        return window!;
    }

    private static AutomationElement[] ReaderWindows(AppSession session) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ReaderWindowId)));

    private static AutomationElement? Find(AutomationElement page, string name) =>
        page.FindFirstDescendant(condition => condition.ByName(name));

    /// <summary>閱讀頁的截圖中接近白色的像素不到一成；郵件若放在白色紙面上，紙面就會佔掉一大塊。</summary>
    private static void AssertMostlyNotWhite(string screenshot)
    {
        using var bitmap = new Bitmap(screenshot);
        int white = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.R >= 235 && pixel.G >= 235 && pixel.B >= 235)
                {
                    white++;
                }
            }
        }

        double share = (double)white / (bitmap.Width * bitmap.Height);
        Assert.True(
            share < 0.1,
            string.Create(CultureInfo.InvariantCulture, $"{share:P1} of {screenshot} is near white; the mail appears to be shown on white paper in the dark theme."));
    }
}
