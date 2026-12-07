using System.Drawing;
using System.Runtime.InteropServices;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 疊在標題列上的搜尋欄可以用滑鼠點選，標題列其他位置仍然可以拖曳視窗。
/// 以視窗的點擊測試訊息詢問視窗（不移動滑鼠、不需要前景），與使用者實際點擊時 Windows 詢問的是同一個問題。
/// </summary>
public sealed partial class TitleBarHitTestTests
{
    private const uint WmNcHitTest = 0x0084;
    private const long HtClient = 1;
    private const long HtCaption = 2;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void The_search_box_on_the_title_bar_takes_clicks_and_the_rest_of_the_title_bar_still_drags_the_window()
    {
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data"],
            PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        });

        Rectangle search = session.FindElement("MailDesk.Search").BoundingRectangle;
        Point center = new(search.Left + (search.Width / 2), search.Top + (search.Height / 2));
        Point left = new(search.Left + 8, center.Y);
        Point emptyTitle = new(search.Left - 40, center.Y);

        long atCenter = 0;
        Assert.True(Wait.UntilTrue(() => (atCenter = HitTest(session.MainWindowHandle, center)) == HtClient, Timeout), $"The middle of the search box {search} answered {atCenter}, not the client area.");
        Assert.Equal(HtClient, HitTest(session.MainWindowHandle, left));
        Assert.Equal(HtCaption, HitTest(session.MainWindowHandle, emptyTitle));
        Assert.Equal(0, session.Close());
    }

    private static long HitTest(nint window, Point screen) =>
        SendMessage(window, WmNcHitTest, 0, ((screen.Y & 0xFFFF) << 16) | (screen.X & 0xFFFF));

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
