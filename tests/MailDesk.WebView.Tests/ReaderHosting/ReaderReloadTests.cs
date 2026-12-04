namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 渲染程序當掉之後的復原：閱讀頁以新的工作階段重新載入，主機可以重送完整的狀態。
/// </summary>
/// <remarks>
/// 不能用瀏覽器自己的重新載入：政策只允許主機預期的那一次頁面載入，其他頂層導覽一律取消，
/// 而且舊工作階段的修訂基準會讓新頁面的 <c>ready</c> 被當成過期。
/// </remarks>
public sealed class ReaderReloadTests
{
    [Fact]
    public Task Reloading_the_page_starts_a_new_session_and_reports_ready_again() => ReaderWindow.RunAsync(async w =>
    {
        // 先送出取代頁面內容的訊息，把修訂基準推上去
        await w.ShowAsync(("m1", "<p>one</p>", 100));
        string before = w.Page.Session!;
        Assert.True(w.Page.IsReady);

        Assert.True(w.Page.Reload());
        Assert.False(w.Page.IsReady);

        await ReaderWindow.WaitUntilAsync(() => w.Page.IsReady, "the reloaded page reports ready", 20000);
        Assert.NotEqual(before, w.Page.Session);

        // 重新載入之後主機可以再送完整的狀態，頁面也照常回報
        await w.ShowAsync(("m2", "<p>two</p>", 100));
        Assert.Contains(w.MessagesOfType("frameLoaded"), message => (string?)message.Fields["id"] == "m2");
    });
}
