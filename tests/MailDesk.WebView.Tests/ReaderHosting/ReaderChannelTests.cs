using MailDesk.Desktop.Reading;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>閱讀頁與主機之間的訊息通道在真實 WebView2 中的實測。</summary>
public sealed class ReaderChannelTests
{
    private const string Evidence = "reader-host.jsonl";

    [Fact]
    public Task Only_messages_of_the_current_session_with_valid_revisions_and_fields_are_accepted() => ReaderWindow.RunAsync(async w =>
    {
        await w.ShowAsync(("m1", "<p>one</p>", 100));
        string session = w.Page.Session!;

        // 模擬受信任頁面被破壞後送出的訊息：主機逐一拒絕，不因為來自受信任頁面就照單全收
        await w.EvaluateAsync($$"""
            chrome.webview.postMessage({ type: 'shown', session: 'ffffffffffffffff', revision: 1, count: 1 });
            chrome.webview.postMessage({ type: 'openFile', session: '{{session}}', revision: 1, path: 'C:\\Windows\\win.ini' });
            chrome.webview.postMessage({ type: 'shown', session: '{{session}}', revision: 1, count: 1, html: '<b>x</b>' });
            chrome.webview.postMessage({ type: 'shown', session: '{{session}}', revision: 9, count: 1 });
            chrome.webview.postMessage({ type: 'shown', session: '{{session}}', revision: 0, count: 1 });
            chrome.webview.postMessage('ready');
            chrome.webview.postMessage({ type: 'shown', session: '{{session}}', revision: 1, count: 'x'.repeat(70000) });
            chrome.webview.postMessage({ type: 'shown', session: '{{session}}', revision: 1, count: 2 });
            """);
        await ReaderWindow.WaitUntilAsync(() => w.MessagesOfType("shown").Any(message => (int?)message.Fields["count"] == 2), "the valid message arrives");

        ReaderMessageRejection[] rejections = [.. w.Rejections];
        EvidenceFile.Append(Evidence, new { check = "page messages", rejections = rejections.Select(rejection => rejection.ToString()) });
        Assert.Equal(
            [
                ReaderMessageRejection.WrongSession,
                ReaderMessageRejection.UnknownType,
                ReaderMessageRejection.UnexpectedFields,
                ReaderMessageRejection.FutureRevision,
                ReaderMessageRejection.StaleRevision,
                ReaderMessageRejection.Malformed,
                ReaderMessageRejection.TooLarge,
            ],
            rejections);
    });

    [Fact]
    public Task Messages_from_a_frame_never_reach_the_channel_even_from_the_same_origin() => ReaderWindow.RunAsync(async w =>
    {
        string session = w.Page.Session!;
        await w.EvaluateAsync("window.probe = document.createElement('iframe'); window.probe.srcdoc = '<p>same origin</p>'; window.probeLoaded = false; window.probe.onload = () => window.probeLoaded = true; document.body.append(window.probe);");
        await RegionWindow.WaitUntilAsync(async () => await w.EvaluateAsync("window.probeLoaded") == "true", "the same-origin frame loads");
        string hasBridge = await w.EvaluateAsync($$"""
            (() => {
              const bridge = window.probe.contentWindow.chrome && window.probe.contentWindow.chrome.webview;
              if (bridge) { bridge.postMessage({ type: 'shown', session: '{{session}}', revision: 0, count: 99 }); }
              return !!bridge;
            })()
            """);
        await w.EvaluateAsync($"chrome.webview.postMessage({{ type: 'shown', session: '{session}', revision: 0, count: 100 }})");
        await ReaderWindow.WaitUntilAsync(() => w.MessagesOfType("shown").Any(message => (int?)message.Fields["count"] == 100), "the page's own message arrives");
        await Task.Delay(500);

        EvidenceFile.Append(Evidence, new { check = "frame messages", frameHasBridge = hasBridge, accepted = w.Messages.Select(message => message.Fields.ToJsonString()) });
        Assert.DoesNotContain(w.Messages, message => (int?)message.Fields["count"] == 99);
    });

    [Fact]
    public Task Two_quick_show_requests_display_only_the_second_and_the_reply_to_the_first_is_discarded() => ReaderWindow.RunAsync(async w =>
    {
        int shownBefore = w.MessagesOfType("shown").Count;
        Assert.True(w.Post("show", TestTrustedPage.Show(("first", "<p>first</p>", 100))));
        Assert.True(w.Post("show", TestTrustedPage.Show(("second", "<p>second</p>", 100))));
        await ReaderWindow.WaitUntilAsync(() => w.MessagesOfType("frameLoaded").Any(message => (string?)message.Fields["id"] == "second"), "the second mail loads");
        await ReaderWindow.WaitUntilAsync(() => w.Rejections.Contains(ReaderMessageRejection.StaleRevision), "the reply to the first is discarded");
        string frames = await w.EvaluateAsync("JSON.stringify([...document.querySelectorAll('iframe')].map((frame) => frame.dataset.id))");

        ReaderMessage[] shown = [.. w.MessagesOfType("shown").Skip(shownBefore)];
        EvidenceFile.Append(Evidence, new
        {
            check = "quick successive shows",
            frames,
            acceptedShown = shown.Select(message => message.Revision),
            rejections = w.Rejections.Select(rejection => rejection.ToString()),
            acceptedFrameLoads = w.MessagesOfType("frameLoaded").Select(message => (string?)message.Fields["id"]),
        });
        Assert.Equal("\"[\\\"second\\\"]\"", frames);
        Assert.Equal([2L], shown.Select(message => message.Revision));
        Assert.DoesNotContain(w.MessagesOfType("frameLoaded"), message => (string?)message.Fields["id"] == "first");
    });
}
