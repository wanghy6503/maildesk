using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Reading;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.Reader;
using HostProtocol = MailDesk.Desktop.Reading.ReaderProtocol;
using TestProtocol = MailDesk.WebView.Tests.Reader.ReaderProtocol;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 信內尋找在真實 WebView2 中的實測：產品的閱讀主機（包含把尋找代理放進郵件框架的部分）、建置好的閱讀頁與產品的協定，
/// 郵件框架是產品配置的沙箱框架（獨立程序、不能執行指令碼）。主機只送出查詢、只收到計數與位置；
/// 命中的標示與目前的命中以開發者工具協定附加到框架自己的目標觀察，頁面與框架都不會知道。
/// </summary>
public sealed class ReaderFindTests
{
    private const string Evidence = "reader-find.jsonl";

    /// <summary>在一個多封郵件的討論串中，每封郵件的命中都計入，總數依畫面上的順序合計。</summary>
    [Fact]
    public Task Find_counts_the_matches_of_every_message_in_the_thread() => RunAsync(async w =>
    {
        await ShowAsync(w, ("m1", "<p>Apple pie and apple tart.</p>"), ("m2", "<p>Nothing to see here.</p>"), ("m3", "<p>ＡＰＰＬＥ juice, then <b>app</b>le cider.</p>"));

        ReadingFindResult result = await FindAsync(w, 1, ["apple"]);

        // 全形的 ＡＰＰＬＥ 與跨越行內元素的 <b>app</b>le 都算
        int[] counts = [await HighlightCountAsync(w, "Apple pie"), await HighlightCountAsync(w, "Nothing to see"), await HighlightCountAsync(w, "juice")];
        Assert.Equal(new ReadingFindResult(1, 4, 1, LimitReached: false), result);
        Assert.Equal([2, 0, 2], counts);
        Assert.True(await HasCurrentAsync(w, "Apple pie"));
        AssertNoRejections(w);
    });

    /// <summary>
    /// 台灣繁體顯示時內文已經轉換：以簡體輸入時，查詢同時帶著原文與簡繁通用的正規化值，正規化值找得到轉換後的文字。
    /// </summary>
    [Fact]
    public Task Simplified_input_finds_the_converted_text_through_its_normalized_value() => RunAsync(async w =>
    {
        await ShowAsync(w, ("m1", "<p>新的軟體版本，請更新軟體。</p>"), ("m2", "<p>Nothing to see here.</p>"));

        ReadingFindResult result = await FindAsync(w, 1, ["软件", "軟體"]);

        Assert.Equal(new ReadingFindResult(1, 2, 1, LimitReached: false), result);
        Assert.Equal(2, await HighlightCountAsync(w, "新的軟體版本"));
        AssertNoRejections(w);
    });

    /// <summary>下一個與上一個跨郵件移動目前的命中，最後一個之後回到第一個、第一個之前回到最後一個。</summary>
    [Fact]
    public Task Next_and_previous_move_across_messages_and_wrap_around() => RunAsync(async w =>
    {
        await ShowAsync(w, ("m1", "<p>first needle, second needle</p>"), ("m2", "<p>third needle</p>"));
        await FindAsync(w, 1, ["needle"]);

        (string Type, int Current, string Holder, string Other)[] steps =
        [
            (ReaderHostMessages.FindNext, 2, "first needle", "third needle"),
            (ReaderHostMessages.FindNext, 3, "third needle", "first needle"),
            (ReaderHostMessages.FindNext, 1, "first needle", "third needle"),
            (ReaderHostMessages.FindPrevious, 3, "third needle", "first needle"),
        ];
        var reached = new List<int?>();
        foreach ((string type, int current, string holder, string other) in steps)
        {
            ReadingFindResult moved = await StepAsync(w, type);
            reached.Add(moved.Current);
            Assert.Equal(current, moved.Current);
            await WaitForAsync(async () => await HasCurrentAsync(w, holder) && !await HasCurrentAsync(w, other), $"match {current} is the current one in the message with '{holder}'");
        }

        EvidenceFile.Append(Evidence, new { check = "next and previous across messages", reached });
        AssertNoRejections(w);
    });

    /// <summary>目前的命中捲到可見：在第一封很長的郵件底部、以及下一個在另一封郵件中時都一樣。</summary>
    [Fact]
    public Task The_current_match_is_scrolled_into_view_across_messages() => RunAsync(async w =>
    {
        await ShowAsync(
            w,
            ("m1", "<div style=\"height:2400px\">top of the first message</div><p>bottom needle</p>"),
            ("m2", "<div style=\"height:1600px\">top of the second message</div><p>later needle</p>"));
        double before = await ScrollYAsync(w);

        await FindAsync(w, 1, ["needle"]);
        (double firstTop, double firstBottom, double viewport) = await CurrentMatchInPageAsync(w, "bottom needle");
        double afterFirst = await ScrollYAsync(w);

        await StepAsync(w, ReaderHostMessages.FindNext);
        (double secondTop, double secondBottom, _) = await CurrentMatchInPageAsync(w, "later needle");

        EvidenceFile.Append(Evidence, new { check = "current match scrolled into view", before, afterFirst, firstTop, firstBottom, secondTop, secondBottom, viewport });
        Assert.True(afterFirst > before, "The page did not scroll to the first match.");
        Assert.InRange(firstTop, 0, viewport);
        Assert.InRange(firstBottom, 0, viewport);
        Assert.InRange(secondTop, 0, viewport);
        Assert.InRange(secondBottom, 0, viewport);
    });

    /// <summary>只標示（搜尋結果開啟的討論串）時沒有目前的命中；清除後所有框架都沒有標示；郵件的文件從頭到尾沒有改變。</summary>
    [Fact]
    public Task Highlighting_only_marks_matches_and_clearing_removes_every_highlight_without_changing_the_documents() => RunAsync(async w =>
    {
        await ShowAsync(w, ("m1", "<p>Report <i>one</i></p>"), ("m2", "<p>報告 and report two</p>"));
        string[] before = [await OuterHtmlAsync(w, "Report one"), await OuterHtmlAsync(w, "report two")];

        ReadingFindResult result = await FindAsync(w, 4, ["report", "報告"], showCurrent: false);

        Assert.Equal(new ReadingFindResult(4, 3, null, LimitReached: false), result);
        int[] counts = [await HighlightCountAsync(w, "Report one"), await HighlightCountAsync(w, "report two")];
        Assert.Equal([1, 2], counts);
        Assert.False(await HasCurrentAsync(w, "Report one"));
        Assert.False(await HasCurrentAsync(w, "report two"));

        // 標示的顏色只在標示期間由文件採用的樣式表提供，結束後移除
        Assert.True(await HasHighlightStyleAsync(w, "Report one"));

        Assert.True(w.Post(ReaderHostMessages.ClearFind));
        w.Page.DeactivateFind();
        await WaitForAsync(async () => await HighlightCountAsync(w, "Report one") == 0 && await HighlightCountAsync(w, "report two") == 0, "every highlight is removed");
        Assert.False(await HasHighlightStyleAsync(w, "Report one"));

        // 再次尋找時，已在框架中的代理照常回應
        Assert.Equal(new ReadingFindResult(5, 3, 1, LimitReached: false), await FindAsync(w, 5, ["report", "報告"]));

        string[] after = [await OuterHtmlAsync(w, "Report one"), await OuterHtmlAsync(w, "report two")];
        Assert.Equal(before, after);
        AssertNoRejections(w);
    });

    /// <summary>整個討論串最多標示 999 個命中，前面的郵件先用，並回報已達上限。</summary>
    [Fact]
    public Task At_most_999_matches_are_highlighted_across_the_thread_and_the_limit_is_reported() => RunAsync(async w =>
    {
        string many = "<p>" + string.Concat(Enumerable.Repeat("x ", 600)) + "</p>";
        await ShowAsync(w, ("m1", "<h1>first</h1>" + many), ("m2", "<h1>second</h1>" + many));

        ReadingFindResult result = await FindAsync(w, 1, ["x"]);
        await WaitForAsync(async () => await HighlightCountAsync(w, "second") == 399, "the second message shows only the remaining highlights");

        Assert.Equal(new ReadingFindResult(1, 999, 1, LimitReached: true), result);
        Assert.Equal(600, await HighlightCountAsync(w, "first"));
    });

    /// <summary>
    /// 主機以開發者工具協定把代理放進郵件框架之後，閱讀區的導覽政策不受影響：使用者按下郵件中的連結仍被取消、交給連結確認，
    /// 郵件留在原處；之後尋找照常進行。
    /// </summary>
    [Fact]
    public Task With_the_find_agents_in_place_a_link_click_is_still_cancelled_and_the_mail_stays() => RunAsync(async w =>
    {
        string target = $"{w.Remote.RemoteOrigin}/landing?id=7";
        await ShowAsync(w, ("m1", $"<a href=\"{target}\" style=\"display:block;width:300px;height:60px\">landing page</a><p>keep me</p>"));
        await FindAsync(w, 1, ["keep"]);
        JsonElement rect = await w.EvaluateJsonAsync("(() => { const r = document.querySelector('iframe[data-message-id=\"m1\"]').getBoundingClientRect(); return [r.left, r.top]; })()");
        var point = new System.Windows.Point(rect[0].GetDouble() + 20, rect[1].GetDouble() + 20);

        for (int attempt = 1; w.Confirmations.Shown.Count == 0; attempt++)
        {
            await w.ClickAsync(point);
            try
            {
                await ReaderWindow.WaitUntilAsync(() => w.Confirmations.Shown.Count > 0, "the click reaches the link confirmation", 3000);
            }
            catch (TimeoutException) when (attempt < 3)
            {
            }
        }

        w.Confirmations.Shown[0].Result.SetResult(MailDesk.Presentation.Feedback.ConfirmationResult.Cancelled);
        await Task.Delay(1000);

        PolicyDecision[] navigations = [.. w.Decisions.Where(decision => decision.Kind == "frame-navigation" && decision.Uri == target)];
        Assert.NotEmpty(navigations);
        Assert.All(navigations, navigation => Assert.Equal(("cancelled", true), (navigation.Decision, navigation.UserInitiated)));
        Assert.Equal(1, (await w.EvaluateJsonAsync("document.querySelectorAll('iframe').length")).GetInt32());
        Assert.Equal(1, await HighlightCountAsync(w, "keep me"));
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
        AssertNoRejections(w);
    });

    private static Task RunAsync(Func<ReaderWindow, Task> test) => ReaderWindow.RunAsync(
        test,
        assets: _ => Path.Combine(AppContext.BaseDirectory, "web", "reader"),
        schema: HostProtocol.Schema);

    /// <summary>送出介面字串與一個討論串，等每封郵件的框架都載入。</summary>
    private static async Task ShowAsync(ReaderWindow w, params (string Id, string Html)[] mails)
    {
        Assert.True(w.Post(ReaderHostMessages.Init, HostProtocol.Init(ReadingStrings.Get, CultureInfo.GetCultureInfo("zh-TW"), reducedMotion: true)));
        var show = new JsonObject
        {
            ["threadId"] = "t1",
            ["hidden"] = null,
            ["items"] = new JsonArray([.. mails.Select(mail => (JsonNode)ReaderCards.Frame(mail.Id, mail.Html, TestProtocol.FrameCsp))]),
        };
        HostProtocol.Validate(ReaderHostMessages.ShowThread, show);
        Assert.True(w.Post(ReaderHostMessages.ShowThread, show));
        await WaitForAsync(
            async () => (await w.EvaluateJsonAsync("document.querySelectorAll('iframe[data-frame-state=\"loaded\"]').length")).GetInt32() == mails.Length,
            "every message frame loads");
    }

    private static async Task<ReadingFindResult> FindAsync(ReaderWindow w, long generation, IReadOnlyList<string> values, bool showCurrent = true)
    {
        int before = w.MessagesOfType(ReaderPageMessages.FindResult).Count;
        JsonObject fields = HostProtocol.Find(generation, values, showCurrent);
        HostProtocol.Validate(ReaderHostMessages.Find, fields);

        // 與閱讀窗格的主機相同：送出查詢之前開始尋找（把代理放進郵件框架）
        w.Page.ActivateFind();
        Assert.True(w.Post(ReaderHostMessages.Find, fields));
        return await NextResultAsync(w, before);
    }

    private static async Task<ReadingFindResult> StepAsync(ReaderWindow w, string type)
    {
        int before = w.MessagesOfType(ReaderPageMessages.FindResult).Count;
        Assert.True(w.Post(type));
        return await NextResultAsync(w, before);
    }

    private static async Task<ReadingFindResult> NextResultAsync(ReaderWindow w, int before)
    {
        await ReaderWindow.WaitUntilAsync(() => w.MessagesOfType(ReaderPageMessages.FindResult).Count > before, "the page reports a find result", 20000);
        ReaderMessage message = w.MessagesOfType(ReaderPageMessages.FindResult)[before];
        Assert.True(ReaderPageActions.TryRead(message, out ReaderPageAction? action), "The find result could not be read.");
        return action!.FindResult!;
    }

    private static void AssertNoRejections(ReaderWindow w)
    {
        Assert.Empty(w.Rejections);
        Assert.Empty(w.MessagesOfType(ReaderPageMessages.Rejected));
    }

    private static Task<double> ScrollYAsync(ReaderWindow w) => EvaluateDoubleAsync(w, "window.scrollY");

    private static async Task<double> EvaluateDoubleAsync(ReaderWindow w, string expression) => (await w.EvaluateJsonAsync(expression)).GetDouble();

    private static async Task<int> HighlightCountAsync(ReaderWindow w, string marker) =>
        (await InFrameAsync(w, marker, "CSS.highlights.has('maildesk-find') ? [...CSS.highlights.get('maildesk-find')].length : 0")).GetInt32();

    private static async Task<bool> HasCurrentAsync(ReaderWindow w, string marker) =>
        (await InFrameAsync(w, marker, "CSS.highlights.has('maildesk-find-current') && CSS.highlights.get('maildesk-find-current').size === 1")).GetBoolean();

    private static async Task<bool> HasHighlightStyleAsync(ReaderWindow w, string marker) =>
        (await InFrameAsync(w, marker, "[...document.adoptedStyleSheets].some((sheet) => [...sheet.cssRules].some((rule) => rule.cssText.includes('::highlight(maildesk-find)')))")).GetBoolean();

    private static async Task<string> OuterHtmlAsync(ReaderWindow w, string marker) =>
        (await InFrameAsync(w, marker, "document.documentElement.outerHTML")).GetString() ?? string.Empty;

    /// <summary>
    /// 目前的命中在受信任頁面可視範圍中的上緣與下緣，以及可視範圍的高度（CSS 像素）。框架標示目前的命中之後，
    /// 頁面收到它的位置才捲動，所以等到命中落在可視範圍內（最多 5 秒）再傳回最後一次量到的值，由呼叫端判斷。
    /// </summary>
    private static async Task<(double Top, double Bottom, double Viewport)> CurrentMatchInPageAsync(ReaderWindow w, string marker)
    {
        await WaitForAsync(() => HasCurrentAsync(w, marker), "the message has the current match");
        string id = marker == "bottom needle" ? "m1" : "m2";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (; ; )
        {
            JsonElement inFrame = await InFrameAsync(w, marker, "(() => { const r = [...CSS.highlights.get('maildesk-find-current')][0].getBoundingClientRect(); return [r.top, r.bottom]; })()");
            JsonElement page = await w.EvaluateJsonAsync(
                $"(() => {{ const r = document.querySelector('iframe[data-message-id=\"{id}\"]').getBoundingClientRect(); return [r.top, window.innerHeight]; }})()");
            double frameTop = page[0].GetDouble();
            (double top, double bottom, double viewport) = (frameTop + inFrame[0].GetDouble(), frameTop + inFrame[1].GetDouble(), page[1].GetDouble());
            if ((top >= 0 && bottom <= viewport) || watch.ElapsedMilliseconds > 5000)
            {
                return (top, bottom, viewport);
            }

            await Task.Delay(25);
        }
    }

    /// <summary>
    /// 在內容含有 <paramref name="marker"/> 的郵件框架中求值。受信任頁面讀不到沙箱框架的內容，
    /// 所以以開發者工具協定附加到框架自己的目標；這只是測試的觀察手段。
    /// </summary>
    private static async Task<JsonElement> InFrameAsync(ReaderWindow w, string marker, string expression)
    {
        string quoted = JsonSerializer.Serialize(marker);
        using JsonDocument targets = JsonDocument.Parse(await w.Core.CallDevToolsProtocolMethodAsync("Target.getTargets", "{}"));
        foreach (JsonElement target in targets.RootElement.GetProperty("targetInfos").EnumerateArray())
        {
            if (target.GetProperty("type").GetString() != "iframe")
            {
                continue;
            }

            using JsonDocument attached = JsonDocument.Parse(await w.Core.CallDevToolsProtocolMethodAsync(
                "Target.attachToTarget",
                JsonSerializer.Serialize(new { targetId = target.GetProperty("targetId").GetString(), flatten = true })));
            string session = attached.RootElement.GetProperty("sessionId").GetString() ?? string.Empty;
            try
            {
                using JsonDocument evaluated = JsonDocument.Parse(await w.Core.CallDevToolsProtocolMethodForSessionAsync(
                    session,
                    "Runtime.evaluate",
                    JsonSerializer.Serialize(new
                    {
                        expression = $"document.body !== null && document.body.textContent.replace(/\\s+/g, ' ').includes({quoted}) ? JSON.stringify({expression}) : null",
                        returnByValue = true,
                    })));
                if (evaluated.RootElement.GetProperty("result").TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    using JsonDocument result = JsonDocument.Parse(value.GetString() ?? "null");
                    return result.RootElement.Clone();
                }
            }
            finally
            {
                await w.Core.CallDevToolsProtocolMethodAsync("Target.detachFromTarget", JsonSerializer.Serialize(new { sessionId = session }));
            }
        }

        throw new InvalidOperationException($"No message frame contains '{marker}'.");
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, string description, int timeoutMilliseconds = 20000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Timed out after {timeoutMilliseconds} ms waiting until {description}.");
            }

            await Task.Delay(25);
        }
    }
}
