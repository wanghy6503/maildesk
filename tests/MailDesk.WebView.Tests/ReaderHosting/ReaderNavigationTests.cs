using System.Windows;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 閱讀主機的導覽、視窗、下載、權限與右鍵選單政策在真實 WebView2 中的實測。點擊與右鍵都用開發者工具協定的滑鼠事件，
/// 不使用作業系統的輸入、不取得焦點；確認對話框、系統瀏覽器、剪貼簿與選單都是記錄用的替身。
/// </summary>
public sealed class ReaderNavigationTests
{
    private const string Evidence = "reader-host.jsonl";

    [Fact]
    public Task A_users_click_on_a_link_is_cancelled_handed_to_the_link_confirmation_and_the_mail_stays() => ReaderWindow.RunAsync(async w =>
    {
        string target = $"{w.Remote.RemoteOrigin}/landing?id=7";
        await w.ShowAsync(("m1", $"<a href=\"{target}\" style=\"display:block;width:300px;height:60px;background:#eef\">landing</a><p>keep me</p>", 200));
        Rect frame = await w.FrameRectAsync("m1");
        int loaded = w.MessagesOfType("frameLoaded").Count;

        int clicks = await ClickUntilAsync(w, new Point(frame.X + 20, frame.Y + 20), () => w.Confirmations.Shown.Count == 1);
        ConfirmationDialog dialog = w.Confirmations.Shown[0].Dialog;
        w.Confirmations.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await Task.Delay(1000);
        int framesAfterCancel = int.Parse(await w.EvaluateAsync("document.querySelectorAll('iframe').length"), System.Globalization.CultureInfo.InvariantCulture);

        await ClickUntilAsync(w, new Point(frame.X + 20, frame.Y + 20), () => w.Confirmations.Shown.Count == 2);
        w.Confirmations.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await ReaderWindow.WaitUntilAsync(() => w.Opener.Opened.Count == 1, "the link is handed to the system browser");

        PolicyDecision[] navigations = [.. w.Decisions.Where(decision => decision.Kind == "frame-navigation" && decision.Uri == target)];
        EvidenceFile.Append(Evidence, new
        {
            check = "link click",
            clicks,
            navigations,
            completions = w.FrameCompletions.Select(completion => completion.Status.ToString()),
            dialog.Title,
            dialog.Message,
            framesAfterCancel,
            frameLoadsAfterClick = w.MessagesOfType("frameLoaded").Count - loaded,
            opened = w.Opener.Opened.Select(uri => uri.AbsoluteUri),
            remoteRequests = w.Remote.Requests.Count,
            remoteConnections = w.Remote.Connections,
        });
        Assert.NotEmpty(navigations);
        Assert.All(navigations, navigation => Assert.Equal(("cancelled", true), (navigation.Decision, navigation.UserInitiated)));
        Assert.Contains("remote.example.com", dialog.Title, StringComparison.Ordinal);
        Assert.Contains(target, dialog.Message, StringComparison.Ordinal);
        Assert.Equal(1, framesAfterCancel);
        Assert.Equal(loaded, w.MessagesOfType("frameLoaded").Count);
        Assert.Equal([target], w.Opener.Opened.Select(uri => uri.AbsoluteUri));
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
    });

    [Fact]
    public Task New_windows_downloads_and_permission_requests_are_refused() => ReaderWindow.RunAsync(async w =>
    {
        await w.EvaluateAsync($$"""
            window.geo = 'pending';
            window.notification = 'pending';
            const popup = window.open('{{w.Remote.RemoteOrigin}}/popup');
            window.popupClosed = popup === null || popup.closed;
            const link = document.createElement('a');
            link.href = './page.css';
            link.download = 'page.css';
            document.body.append(link);
            link.click();
            navigator.geolocation.getCurrentPosition(() => window.geo = 'granted', (error) => window.geo = 'denied:' + error.code);
            Notification.requestPermission().then((result) => window.notification = result);
            """);
        await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("window.geo !== 'pending' && window.notification !== 'pending'") == "true", "the permission requests are answered");
        await ReaderWindow.WaitUntilAsync(() => w.Decisions.Any(decision => decision.Kind == "download"), "the download is refused");
        string geo = await w.EvaluateAsync("window.geo");
        string notification = await w.EvaluateAsync("window.notification");
        string popupClosed = await w.EvaluateAsync("window.popupClosed");

        PolicyDecision window = w.Decisions.Single(decision => decision.Kind == "new-window");
        EvidenceFile.Append(Evidence, new
        {
            check = "new window, download and permissions",
            decisions = w.Decisions.Where(decision => decision.Kind is "new-window" or "download" or "permission"),
            geo,
            notification,
            popupClosed,
            confirmations = w.Confirmations.Shown.Count,
        });
        Assert.Equal("refused", window.Decision);
        Assert.Equal(window.UserInitiated ? 1 : 0, w.Confirmations.Shown.Count);
        Assert.Equal("cancelled", w.Decisions.Single(decision => decision.Kind == "download").Decision);
        Assert.All(w.Decisions.Where(decision => decision.Kind == "permission"), decision => Assert.Equal("Deny", decision.Decision));
        Assert.Contains(w.Decisions, decision => decision.Kind == "permission" && decision.Uri == "Geolocation");
        Assert.Equal("\"denied:1\"", geo);
        Assert.Equal("\"denied\"", notification);
        Assert.Equal("true", popupClosed);
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
    });

    [Fact]
    public Task A_right_click_is_handled_and_the_native_menu_offers_the_link_address_and_selection_actions() => ReaderWindow.RunAsync(async w =>
    {
        string target = $"{w.Remote.RemoteOrigin}/document";
        await w.ShowAsync(("m1", $"""
            <a href="{target}" style="display:block;width:300px;height:40px;margin:0">https://bank.example/</a>
            <a href="mailto:alice@example.com?subject=Hi" style="display:block;width:300px;height:40px;margin:0">write to alice</a>
            <p style="font:24px/30px sans-serif;margin:0">SelectMe please</p>
            """, 200));
        Rect frame = await w.FrameRectAsync("m1");
        Point onLink = new(frame.X + 20, frame.Y + 20);
        Point onMailto = new(frame.X + 20, frame.Y + 60);
        Point onText = new(frame.X + 30, frame.Y + 95);

        w.ContextMenu.Choose = items => items.Single(item => item.Command == ReaderMenuCommand.CopyLink);
        await ClickUntilAsync(w, onLink, () => w.ContextMenu.Shown.Count == 1, "right");
        await ReaderWindow.WaitUntilAsync(() => w.Clipboard.Texts.Count == 1, "the link is copied");
        (Point position, IReadOnlyList<ReaderMenuItem> linkItems) = w.ContextMenu.Shown[0];

        w.ContextMenu.Choose = items => items.Single();
        await ClickUntilAsync(w, onMailto, () => w.ContextMenu.Shown.Count == 2, "right");
        await ReaderWindow.WaitUntilAsync(() => w.Clipboard.Texts.Count == 2, "the address is copied");

        await w.ClickAsync(onText, clickCount: 2);
        w.ContextMenu.Choose = items => items.Single(item => item.Command == ReaderMenuCommand.CopyText);
        await ClickUntilAsync(w, onText, () => w.ContextMenu.Shown.Count == 3, "right");
        await ReaderWindow.WaitUntilAsync(() => w.Clipboard.Texts.Count == 3, "the selection is copied");

        w.ContextMenu.Choose = items => items.Single(item => item.Command == ReaderMenuCommand.OpenLink);
        await ClickUntilAsync(w, onLink, () => w.ContextMenu.Shown.Count == 4, "right");
        await ReaderWindow.WaitUntilAsync(() => w.Confirmations.Shown.Count == 1, "opening the link asks for confirmation");
        ConfirmationDialog dialog = w.Confirmations.Shown[0].Dialog;
        w.Confirmations.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        PolicyDecision[] menus = [.. w.Decisions.Where(decision => decision.Kind == "context-menu")];
        EvidenceFile.Append(Evidence, new
        {
            check = "context menu",
            menus,
            presented = w.ContextMenu.Shown.Select(shown => new { shown.Position.X, shown.Position.Y, items = shown.Items.Select(item => $"{item.Command}: {item.Value}") }),
            clicked = new { onLink.X, onLink.Y },
            clipboard = w.Clipboard.Texts,
            dialog.Message,
            dialog.DontAskAgainText,
        });
        Assert.All(menus, menu => Assert.StartsWith("handled", menu.Decision, StringComparison.Ordinal));
        Assert.Equal(
            [new ReaderMenuItem(ReaderMenuCommand.OpenLink, linkItems[0].Text, target, "https://bank.example/"), new ReaderMenuItem(ReaderMenuCommand.CopyLink, linkItems[1].Text, target)],
            linkItems);
        Assert.Equal(onLink.X, position.X, 2.0);
        Assert.Equal(onLink.Y, position.Y, 2.0);
        Assert.Equal(target, w.Clipboard.Texts[0]);
        Assert.Equal("alice@example.com", w.Clipboard.Texts[1]);
        Assert.Equal("SelectMe", w.Clipboard.Texts[2].Trim());
        Assert.Contains("bank.example", dialog.Message, StringComparison.Ordinal);
        Assert.Null(dialog.DontAskAgainText);
        Assert.Empty(w.Opener.Opened);
    });

    /// <summary>
    /// 按一下直到預期的結果出現（最多三次）。合成的點擊偶爾落在受信任頁面的框架元素上而沒有進入框架，重送即可；次數記在證據中。
    /// </summary>
    private static async Task<int> ClickUntilAsync(ReaderWindow w, Point point, Func<bool> done, string button = "left")
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await w.ClickAsync(point, button);
            try
            {
                await ReaderWindow.WaitUntilAsync(done, "the click to take effect", 3000);
                return attempt;
            }
            catch (TimeoutException) when (attempt < 3)
            {
            }
        }

        return 3;
    }
}
