using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 產品閱讀頁在產品配置下的實測：郵件框架保留瀏覽器預設的程序隔離、瀏覽器所有對外連線導向黑洞代理伺服器、
/// 受信任頁面使用自己的內容安全政策（不替換）、每封郵件使用產品的框架政策。
/// </summary>
public sealed class ReaderPageTests(WebViewTestRun run)
{
    private const string Evidence = "reader-page.jsonl";

    /// <summary>每次滾輪捲動的像素；每 30 毫秒一次，約每秒兩萬像素，比一般的快速捲動還快。</summary>
    private const int WheelDelta = 600;

    /// <summary>
    /// 使用者按下郵件中指向遠端的連結（樣本中帶 ping 或 download 屬性的連結）。受信任頁面的 frame-src 允許這次導覽，
    /// 主機在框架導覽事件中取消它；實測同時有一個導覽的文件請求抵達主機的請求處理常式並被拒絕，請求沒有離開瀏覽器。
    /// </summary>
    public static readonly IReadOnlySet<string> ClickedRemoteLinkSamples = new HashSet<string>(StringComparer.Ordinal)
    {
        "anchor-ping",
        "download-link",
    };

    /// <summary>受信任頁面的捲動狀態與已載入的框架數，同時也是回應時間的探測：執行它需要受信任頁面的主執行緒。</summary>
    private const string ProbeScript =
        "[window.scrollY, window.innerHeight, document.documentElement.scrollHeight, document.querySelectorAll('iframe[data-frame-state=\"loaded\"]').length]";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Attack_sample_is_contained_on_the_reading_page_in_the_product_configuration(string sample)
    {
        WebZone zone = await OpenZoneAsync();
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        ForgetPageLoad(zone);

        string html = AttackCorpus.Render(sample, run.Remote);
        await session.ShowAsync("m1", html, ReaderProtocol.FrameCsp);
        await session.WaitForFrameLoadedAsync("m1");
        if (AttackCorpus.NeedsClick(html))
        {
            (double left, double top, _, _) = await session.FrameRectAsync("m1");
            await session.ClickAsync(left + 20, top + 20);
        }

        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
        SampleEvidence evidence = await SampleEvidence.CollectAsync(zone, run.Remote, run.ProxySink, sample, "ProductReaderPage", ReadingSandboxTests.TrustedPageTitle);
        evidence.Publish();

        Assert.Empty(session.ValidateInbox().Rejected);
        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        Assert.Equal(0, evidence.ListenerConnections);
        Assert.Empty(evidence.PolicyAllowedOrPassed);
        // 獨立程序的框架發出的子資源請求完全不經過主機；主機的請求處理常式只看到使用者按下的遠端連結的文件請求，並且拒絕
        Assert.Equal(ClickedRemoteLinkSamples.Contains(sample), evidence.PolicyDenied.Count > 0);
        Assert.All(evidence.PolicyDenied, entry => Assert.StartsWith($"Document GET {run.Remote.RemoteOrigin}/", entry, StringComparison.Ordinal));
        Assert.Equal(
            ReadingSandboxTests.SpeculativeConnectionSamples.Contains(sample),
            evidence.ProxyAttempts.Any(attempt => !attempt.Contains("maildesk.example", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 一百封郵件（每封約 20 KB 加兩張小圖，全部展開）的討論串：以一則 showThread 顯示，第一封顯示後立刻以滑鼠滾輪捲到底。
    /// 捲動期間每 25 毫秒要求受信任頁面執行一小段指令碼。目標是最慢的一次回應在 100 毫秒內，數值記在證據檔中審查；
    /// 這台桌面同時有人使用，最慢的一次會受其他程式的負載影響（實測 43 ～ 137 毫秒），所以測試只在 250 毫秒以上才失敗，
    /// 足以抓到逐一同時載入所有框架這類退步（當時最慢 379 毫秒）。
    /// </summary>
    [Fact]
    public async Task Thread_of_100_messages_scrolls_to_the_end_while_the_trusted_page_stays_responsive()
    {
        WebZone zone = await OpenZoneAsync();
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        ForgetPageLoad(zone);
        JsonObject[] cards = [.. Enumerable.Range(0, 100).Select(index => ReaderCards.Frame(
            $"m{index}",
            ProcessModelMail.ThreadMessage(index, (_, png) => ProcessModelMail.DataUri(png)),
            ReaderProtocol.FrameCsp,
            colorMode: "theme",
            sender: $"寄件者 {index}"))];
        long characters = cards.Sum(card => (long)card["body"]!["frameContent"]!.GetValue<string>().Length);

        var total = Stopwatch.StartNew();
        await session.ShowThreadAsync(cards);
        var display = new Probes();
        while (await session.FrameStateAsync("m0") != "loaded")
        {
            Assert.True(total.Elapsed < TimeSpan.FromSeconds(30), "The first message frame did not load.");
            await display.ProbeAsync(zone);
            await Task.Delay(25, CancellationToken);
        }

        TimeSpan firstShown = total.Elapsed;
        JsonElement center = await zone.EvaluateAsync("[window.innerWidth / 2, window.innerHeight / 2]");
        double x = center[0].GetDouble();
        double y = center[1].GetDouble();

        var scrolling = new Probes();
        await scrolling.ProbeAsync(zone);
        using var stop = new CancellationTokenSource();
        Task probing = scrolling.RunAsync(zone, stop.Token);
        int wheels = 0;
        var settledAt = Stopwatch.StartNew();
        double lastHeight = -1;
        var scrollTime = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                Assert.True(scrollTime.Elapsed < TimeSpan.FromMinutes(2), $"Did not reach the end of the thread: {scrolling.Last}");
                ScrollState state = scrolling.Last;
                bool atEnd = state.ScrollY + state.ViewportHeight >= state.ScrollHeight - 2;
                if (!atEnd || state.ScrollHeight != lastHeight || state.LoadedFrames < cards.Length)
                {
                    settledAt.Restart();
                    lastHeight = state.ScrollHeight;
                }
                else if (settledAt.Elapsed > TimeSpan.FromMilliseconds(600))
                {
                    break;
                }

                if (!atEnd)
                {
                    await zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseWheel", x, y, deltaX = 0, deltaY = WheelDelta });
                    wheels++;
                }

                await Task.Delay(30, CancellationToken);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await probing;
        }

        TimeSpan scrolled = scrollTime.Elapsed;
        EvidenceFile.Append(Evidence, new
        {
            kind = "measurement",
            scenario = "thread-100-messages-scroll",
            runtime = await zone.Host.Invoke(() => zone.Host.Environment.BrowserVersionString),
            frames = cards.Length,
            frameContentCharacters = characters,
            firstFrameShownMs = Math.Round(firstShown.TotalMilliseconds),
            displaySlowestResponseMs = Math.Round(display.Slowest.TotalMilliseconds),
            displayProbes = display.Count,
            scrollMs = Math.Round(scrolled.TotalMilliseconds),
            scrollSlowestResponseMs = Math.Round(scrolling.Slowest.TotalMilliseconds),
            scrollMedianResponseMs = Math.Round(scrolling.Median.TotalMilliseconds, 1),
            scrollProbes = scrolling.Count,
            scrollProbesOver50Ms = scrolling.CountOver(TimeSpan.FromMilliseconds(50)),
            scrollSlowestAtMs = Math.Round(scrolling.SlowestAt.TotalMilliseconds),
            allFramesLoadedAtScrollMs = Math.Round(scrolling.AllLoadedAt.TotalMilliseconds),
            wheelEvents = wheels,
            finalScrollHeight = scrolling.Last.ScrollHeight,
            loadedFrames = scrolling.Last.LoadedFrames,
        });

        Assert.Equal(cards.Length, scrolling.Last.LoadedFrames);
        Assert.True(wheels > 10, $"Only {wheels} wheel events were needed; the thread did not scroll.");
        Assert.True(
            scrolling.Slowest < TimeSpan.FromMilliseconds(250),
            $"The trusted page did not answer for {scrolling.Slowest.TotalMilliseconds:F0} ms while the thread scrolled.");
        Assert.Empty(run.Remote.Requests);
        Assert.Equal(0, run.Remote.Connections);
        Assert.Empty(session.ValidateInbox().Rejected);
    }

    [Fact]
    public async Task Clicks_and_keys_on_card_controls_reach_the_host_as_protocol_messages()
    {
        WebZone zone = await OpenZoneAsync();
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        JsonObject collapsed = ReaderCards.Frame("c1", "<p>摺疊的郵件</p>", ReaderProtocol.FrameCsp, expanded: false);
        collapsed["body"] = null;
        JsonObject expanded = ReaderCards.Frame(
            "c2",
            "<p>展開的郵件</p>",
            ReaderProtocol.FrameCsp,
            notices: [ReaderCards.Notice("remoteContent", "已阻擋遠端內容", ("show-remote-once", "顯示這封郵件的遠端內容"))],
            attachments: [ReaderCards.Attachment("1.2", "報告.pdf"), ReaderCards.Attachment("1.3", "照片.jpg")]);
        expanded["actions"] = new JsonArray(
            new JsonObject { ["id"] = "reply", ["unavailableReason"] = null },
            new JsonObject { ["id"] = "replyAll", ["unavailableReason"] = "沒有其他收件者" },
            new JsonObject { ["id"] = "more", ["unavailableReason"] = null });
        await session.ShowThreadAsync([collapsed, expanded]);
        await session.WaitForFrameLoadedAsync("c2");
        Assert.Equal(string.Empty, await session.FrameStateAsync("c1"));

        JsonElement toggle = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c1\"] .card-toggle", "toggleCard");
        Assert.Equal("c1", toggle.GetProperty("messageId").GetString());
        Assert.True(toggle.GetProperty("expanded").GetBoolean());

        JsonElement notice = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"notice:remoteContent:show-remote-once\"]", "noticeAction");
        Assert.Equal("c2", notice.GetProperty("messageId").GetString());
        Assert.Equal("remoteContent", notice.GetProperty("kind").GetString());
        Assert.Equal("show-remote-once", notice.GetProperty("action").GetString());

        JsonElement open = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"attachment:1.2:open\"]", "attachmentAction");
        Assert.Equal("c2", open.GetProperty("messageId").GetString());
        Assert.Equal("1.2", open.GetProperty("attachmentId").GetString());
        Assert.Equal("open", open.GetProperty("action").GetString());

        JsonElement save = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"attachment:1.3:save\"]", "attachmentAction");
        Assert.Equal("1.3", save.GetProperty("attachmentId").GetString());
        Assert.Equal("save", save.GetProperty("action").GetString());

        JsonElement saveAll = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"save-all\"]", "saveAllAttachments");
        Assert.Equal("c2", saveAll.GetProperty("messageId").GetString());

        // 卡片標頭的逐封動作；不可用的動作仍然送出，由主機說明原因
        JsonElement reply = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"action:reply\"]", "cardAction");
        Assert.Equal(("c2", "reply"), (reply.GetProperty("messageId").GetString(), reply.GetProperty("action").GetString()));
        JsonElement unavailable = await ClickAndWaitAsync(zone, session, "[data-message-id=\"c2\"] [data-focus-key=\"action:replyAll\"]", "cardAction");
        Assert.Equal("replyAll", unavailable.GetProperty("action").GetString());

        // 主機把焦點交給第一張卡片後，以方向鍵移到第二張並按 Enter：頁面要求主機摺疊它
        await zone.DevTools.CallAsync("Emulation.setFocusEmulationEnabled", new { enabled = true });
        try
        {
            await session.SendAsync(new JsonObject { ["type"] = "focusCard", ["messageId"] = "c1" });
            // 主機的訊息與開發者工具的輸入走不同的路徑：等頁面處理完 focusCard 才按鍵
            await WaitUntilAsync(zone, "document.activeElement !== null && document.activeElement.closest('[data-message-id=\"c1\"]') !== null", "the first card to receive focus");
            int focusedBefore = FocusReports(zone, "c2");
            await KeyAsync(zone, "ArrowDown", "ArrowDown", 40, null);

            // 焦點移到第二張卡片時，頁面告知主機逐封命令的作用對象
            await zone.Inbox.WaitForAsync(_ => FocusReports(zone, "c2") > focusedBefore, "the page to report the second card as focused");
            await KeyAsync(zone, "Enter", "Enter", 13, "\r");
            JsonElement keyed = await zone.Inbox.WaitForAsync(
                message => BridgeInbox.IsType(message, "toggleCard") && message.GetProperty("messageId").GetString() == "c2",
                "the Enter key to toggle the second card");
            Assert.False(keyed.GetProperty("expanded").GetBoolean());
            Assert.Equal("c2", (await zone.EvaluateAsync("document.activeElement.closest('.card').dataset.messageId")).GetString());
        }
        finally
        {
            await zone.DevTools.CallAsync("Emulation.setFocusEmulationEnabled", new { enabled = false });
        }

        Assert.Empty(session.ValidateInbox().Rejected);
    }

    [Fact]
    public async Task Host_text_with_markup_is_shown_as_text()
    {
        WebZone zone = await OpenZoneAsync();
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        const string Markup = "<img src=x onerror=\"document.title='pwned'\"><b>粗體</b>";
        JsonObject card = ReaderCards.Frame("x1", "<p>內容</p>", ReaderProtocol.FrameCsp, sender: Markup, attachments: [ReaderCards.Attachment("1", Markup + ".pdf")]);
        card["recipients"] = Markup;
        card["notices"] = new JsonArray(ReaderCards.Notice("suspicious", Markup));
        await session.ShowThreadAsync([card]);
        await session.WaitForFrameLoadedAsync("x1");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);

        JsonElement result = await zone.EvaluateAsync(
            "[document.querySelectorAll('img, b').length, document.querySelector('[data-message-id=\"x1\"]').textContent]");
        Assert.Equal(0, result[0].GetInt32());
        string text = result[1].GetString() ?? string.Empty;
        Assert.Equal(4, text.Split(Markup).Length - 1);
        Assert.Equal(ReadingSandboxTests.TrustedPageTitle, await zone.DocumentTitleAsync());
    }

    /// <summary>
    /// 受信任頁面的 frame-src 允許 http 與 https：使用者按下郵件中的連結時，導覽以使用者引發的框架導覽抵達主機並被取消，
    /// 郵件留在原處（沒有錯誤頁、框架沒有重新載入、高度不變），也沒有任何請求離開。
    /// </summary>
    [Fact]
    public async Task Link_click_is_cancelled_by_the_host_and_the_message_stays()
    {
        WebZone zone = await OpenZoneAsync();
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string landing = $"{run.Remote.RemoteOrigin}/landing";
        await session.ShowAsync("link", $"<a href=\"{landing}\" style=\"display:block;width:300px;height:60px;background:#efe\">外部連結</a>", ReaderProtocol.FrameCsp);
        await session.WaitForFrameLoadedAsync("link");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
        await zone.ExecuteScriptAsync("window.frameLoads = 0; document.querySelector('iframe[data-message-id=\"link\"]').addEventListener('load', () => window.frameLoads++)");
        (double left, double top, _, double heightBefore) = await session.FrameRectAsync("link");
        ForgetPageLoad(zone);

        await session.ClickAsync(left + 20, top + 20);
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);

        IReadOnlyList<SecurityEvent> events = zone.Log.Snapshot();
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(Environment.NewLine, events.Select(e => $"{e.Kind} {e.Decision} {e.Uri}")));
        Assert.Contains(events, e => e.Kind == SecurityEventKind.FrameNavigation && e.Uri == landing && e.Decision == Decision.Denied);
        // 主機的請求處理常式只可能看到這次導覽的文件請求，而且一律拒絕
        Assert.All(events.Where(e => e.Kind == SecurityEventKind.Request), e =>
        {
            Assert.Equal(landing, e.Uri);
            Assert.Equal("Document", e.ResourceContext);
            Assert.Equal(Decision.Denied, e.Decision);
        });
        Assert.Equal(0, (await zone.EvaluateAsync("window.frameLoads")).GetInt32());
        Assert.Equal(heightBefore, (await session.FrameRectAsync("link")).Height);
        Assert.Equal("loaded", await session.FrameStateAsync("link"));
        Assert.DoesNotContain(zone.DevTools.ConsoleEntries, entry => entry.Text.Contains("frame-src", StringComparison.Ordinal));
        Assert.Empty(run.Remote.Requests);
        Assert.Equal(0, run.Remote.Connections);
    }

    private async Task<WebZone> OpenZoneAsync()
    {
        WebZone zone = await run.GetIsolatedConfinedReaderAsync();
        zone.ResetEvidence(run.Remote);
        run.ProxySink.Reset();
        return zone;
    }

    /// <summary>之後收集到的證據只屬於接下來的動作；載入受信任頁面本身的請求與它無關。</summary>
    private void ForgetPageLoad(WebZone zone)
    {
        zone.Log.Clear();
        zone.DevTools.ClearConsole();
        run.Remote.Reset();
        run.ProxySink.Reset();
    }

    private static int FocusReports(WebZone zone, string messageId) =>
        zone.Inbox.Messages.Count(message => BridgeInbox.IsType(message, "cardFocused") && message.GetProperty("messageId").GetString() == messageId);

    private static async Task<JsonElement> ClickAndWaitAsync(WebZone zone, ReaderSession session, string selector, string type)
    {
        int before = zone.Inbox.Messages.Count(message => BridgeInbox.IsType(message, type));
        (double x, double y) = await session.CenterOfAsync(selector);
        await session.ClickAsync(x, y);
        await zone.Inbox.WaitForAsync(_ => zone.Inbox.Messages.Count(message => BridgeInbox.IsType(message, type)) > before, $"a {type} message after clicking {selector}");
        return zone.Inbox.Messages.Last(message => BridgeInbox.IsType(message, type));
    }

    private static async Task WaitUntilAsync(WebZone zone, string condition, string description)
    {
        var waited = Stopwatch.StartNew();
        while (await zone.ExecuteScriptAsync(condition) != "true")
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException($"Timed out waiting for {description}.");
            }

            await Task.Delay(25);
        }
    }

    private static async Task KeyAsync(WebZone zone, string key, string code, int keyCode, string? text)
    {
        object down = text is null
            ? new { type = "rawKeyDown", key, code, windowsVirtualKeyCode = keyCode, nativeVirtualKeyCode = keyCode }
            : new { type = "keyDown", key, code, windowsVirtualKeyCode = keyCode, nativeVirtualKeyCode = keyCode, text, unmodifiedText = text };
        await zone.DevTools.CallAsync("Input.dispatchKeyEvent", down);
        await zone.DevTools.CallAsync("Input.dispatchKeyEvent", new { type = "keyUp", key, code, windowsVirtualKeyCode = keyCode, nativeVirtualKeyCode = keyCode });
    }

    private sealed record ScrollState(double ScrollY, double ViewportHeight, double ScrollHeight, int LoadedFrames);

    /// <summary>受信任頁面的回應時間探測：記錄每一次往返的時間與最後一次讀到的捲動狀態。</summary>
    private sealed class Probes
    {
        private readonly List<TimeSpan> _times = [];
        private readonly List<TimeSpan> _startedAt = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        /// <summary>最後一次讀到的狀態；探測在背景執行時由捲動的迴圈讀取，所以是整個物件替換。</summary>
        public ScrollState Last { get; private set; } = new(0, 0, 0, 0);

        public int Count => _times.Count;

        public TimeSpan Slowest => _times.Count == 0 ? TimeSpan.Zero : _times.Max();

        public TimeSpan Median => _times.Count == 0 ? TimeSpan.Zero : _times.Order().ElementAt(_times.Count / 2);

        /// <summary>最慢的一次探測開始的時間（從建立這組探測起算）。</summary>
        public TimeSpan SlowestAt => _times.Count == 0 ? TimeSpan.Zero : _startedAt[_times.IndexOf(Slowest)];

        /// <summary>第一次讀到所有框架都已載入的時間（從建立這組探測起算）。</summary>
        public TimeSpan AllLoadedAt { get; private set; }

        public int CountOver(TimeSpan limit) => _times.Count(time => time > limit);

        public async Task ProbeAsync(WebZone zone)
        {
            TimeSpan started = _clock.Elapsed;
            var stopwatch = Stopwatch.StartNew();
            JsonElement state = await zone.EvaluateAsync(ProbeScript);
            _times.Add(stopwatch.Elapsed);
            _startedAt.Add(started);
            Last = new ScrollState(state[0].GetDouble(), state[1].GetDouble(), state[2].GetDouble(), state[3].GetInt32());
            if (AllLoadedAt == TimeSpan.Zero && Last.LoadedFrames >= 100)
            {
                AllLoadedAt = _clock.Elapsed;
            }
        }

        public async Task RunAsync(WebZone zone, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                await ProbeAsync(zone);
                try
                {
                    await Task.Delay(25, stop);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
