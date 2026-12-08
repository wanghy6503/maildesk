using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 郵件清單以日期分組時仍然虛擬化：只建立畫面附近的列。沒有虛擬化時第一頁的每一列都會建立出來，
/// 一頁一百列的搜尋結果切換一次要好幾秒，啟動時第一次的版面配置也跟著變重。
/// </summary>
/// <remarks>
/// 以三百封（一百個討論串）的合成信箱、矮的視窗啟動：第一頁載入五十列，畫面只容得下幾列，
/// 加上前後各一頁的快取也遠少於五十列。只使用 UI Automation 讀取元素，不送出輸入、不把視窗帶到前景。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class ListVirtualizationTests
{
    private const int Messages = 300;
    private const int FirstPage = 50;

    /// <summary>可見的列加上前後各一頁的快取在這個視窗高度下的上限，留有餘裕但明顯少於第一頁。</summary>
    private const int MaxRealizedRows = 35;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void The_grouped_mail_list_creates_only_the_rows_near_the_viewport()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = directory =>
            {
                ProfileSettings.InChinese().ManualMarkRead().Window(40, 40, 1280, 600).WriteTo(directory);
                SyntheticMailbox.Create(directory, Messages);
            },
        };

        using AppSession session = AppSession.Launch(options);
        try
        {
            AutomationElement rows = session.FindElement(ShellIds.ListRows, Timeout);
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, Timeout), "The list did not show any rows.");
            Shell.Settle();

            int realized = PerfUi.Rows(rows).Length;
            Assert.InRange(realized, 1, MaxRealizedRows);
            Assert.True(realized < FirstPage, $"All {realized} rows of the first page were created; the list is not virtualizing.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("list-virtualization");
            throw;
        }
    }
}
