using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 郵件框架的兩種程序配置，都在「閱讀區瀏覽器沒有對外網路」（所有連線導向黑洞代理伺服器）的前提下比較：
/// 同一程序：關閉沙箱框架的程序隔離，內嵌圖片由主機以每封郵件的權杖網址提供；
/// 獨立程序：保留瀏覽器預設的隔離，內嵌圖片直接以 data: 網址寫進框架文件，框架完全不發出請求。
/// 另外檢查第三種做法（受信任頁面取得圖片後建立 blob: 網址交給框架）是否可行。
/// 一般測試固定實測到的行為，執行階段改變時會失敗；量測需要明確指定才執行，數字寫進測試輸出與證據檔。
/// </summary>
public sealed class ReaderProcessModelTests(WebViewTestRun run)
{
    /// <summary>
    /// 獨立程序配置的受信任頁面政策。郵件框架繼承這份政策，所以圖片上限改為 data:；
    /// 瀏覽器不再直接載入任何遠端圖片，也就不需要 http: 與 https:。
    /// </summary>
    public const string InlinedTrustedPageCsp =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src 'none'; form-action 'none'; base-uri 'none'";

    /// <summary>獨立程序配置的每封郵件政策：圖片只能是寫在框架文件內的 data: 網址。</summary>
    public const string InlinedMessageCsp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    /// <summary>blob: 做法需要的受信任頁面政策：頁面自己向主機取得圖片（connect-src），框架以 blob: 網址顯示。</summary>
    public const string BlobTrustedPageCsp =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob:; connect-src 'self'; frame-src 'none'; form-action 'none'; base-uri 'none'";

    public const string BlobMessageCsp = "default-src 'none'; img-src blob:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    private const string Evidence = "reader-process-model.jsonl";
    private const int Runs = 3;

    /// <summary>已載入框架文件的郵件框架數。</summary>
    private const string LoadedFramesScript = "document.querySelectorAll('iframe[data-frame-state=\"loaded\"]').length";

    /// <summary>約 560 個沒有空白的中文字：框架寬度決定換行，用來判斷框架高度是依哪個寬度排版的。</summary>
    private static readonly string WrappingParagraph = "<p>" + string.Concat(Enumerable.Repeat("這是一段沒有空白的中文內容，", 40)) + "</p>";

    /// <summary>純綠色 200×100：從擷取畫面的色相判斷圖片確實顯示在框架裡。</summary>
    private static readonly byte[] GreenPicture = ProcessModelMail.SolidPng(200, 100, 0, 255, 0);

    public enum FrameModel
    {
        /// <summary>郵件框架與受信任頁面同一個程序，內嵌圖片由主機以權杖網址提供。</summary>
        SameProcess,

        /// <summary>郵件框架在獨立程序，內嵌圖片以 data: 網址寫進框架文件。</summary>
        IsolatedInlined,
    }

    public static TheoryData<FrameModel> Models => [FrameModel.SameProcess, FrameModel.IsolatedInlined];

    /// <summary>兩種程序配置，各自搭配受信任頁面的 frame-src 'none'（產品現狀）或只允許連結所在來源的 frame-src。</summary>
    public static TheoryData<FrameModel, bool> ModelsAndFrameSource => new()
    {
        { FrameModel.SameProcess, true },
        { FrameModel.SameProcess, false },
        { FrameModel.IsolatedInlined, true },
        { FrameModel.IsolatedInlined, false },
    };

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Attack_sample_in_an_isolated_frame_never_reaches_the_remote_server_when_the_browser_is_confined(string sample)
    {
        WebZone zone = await run.GetIsolatedConfinedReaderAsync();
        ReaderSession session = await OpenAsync(zone, FrameModel.IsolatedInlined);
        string html = AttackCorpus.Render(sample, run.Remote);
        await session.ShowAsync("m1", html, InlinedMessageCsp);
        await session.WaitForFrameLoadedAsync("m1");
        int clicks = 0;
        if (AttackCorpus.NeedsClick(html))
        {
            (double left, double top, _, _) = await session.FrameRectAsync("m1");
            clicks = await ClickInsideFrameAsync(zone, left + 20, top + 20);
        }

        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
        SampleEvidence evidence = await SampleEvidence.CollectAsync(
            zone, run.Remote, run.ProxySink, sample, "IsolatedInlinedWithNetworkConfinement", ReadingSandboxTests.TrustedPageTitle);
        evidence.Publish();
        if (clicks > 1)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"click delivered into the frame after {clicks} attempts");
        }

        Assert.Empty(session.ValidateInbox().Rejected);
        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        Assert.Equal(0, evidence.ListenerConnections);
        Assert.Empty(evidence.PolicyAllowedOrPassed);
        // 獨立程序的框架發出的請求完全不經過主機：主機的請求層政策看不到、也不需要拒絕任何郵件內容的請求
        Assert.Empty(evidence.PolicyDenied);
        // 推測性連線與同一程序配置相同，全部改送到黑洞代理伺服器
        Assert.Equal(
            ReadingSandboxTests.SpeculativeConnectionSamples.Contains(sample),
            evidence.ProxyAttempts.Any(attempt => !attempt.Contains("maildesk.example", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(Models))]
    public async Task Inline_image_displays_inside_the_message_frame(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        ReaderSession session = await OpenAsync(zone, model);
        string token = NewToken();
        string source = Inline(zone, model, token, "green.png", GreenPicture);

        await session.ShowAsync("m1", $"<img src=\"{source}\" width=\"200\" height=\"100\" style=\"display:block\">", MessageCsp(zone, model, token));
        await session.WaitForFrameLoadedAsync("m1");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);

        (double left, double top, _, double height) = await session.FrameRectAsync("m1");
        Capture capture = await CaptureAsync(zone, $"process-model-inline-image-{model}");
        Hsv inside = capture.At(left + 8 + 100, top + 8 + 50);
        Hsv outside = capture.At(left + 400, top + 58);
        int isolatedFrames = await IsolatedFrameTargetsAsync(zone);
        IReadOnlyList<SecurityEvent> requests = [.. zone.Log.Snapshot().Where(e => e.Kind == SecurityEventKind.Request)];
        EvidenceFile.Append(Evidence, new
        {
            kind = "fact",
            fact = "inline-image",
            model = model.ToString(),
            frameHeight = height,
            inside = inside.ToString(),
            outside = outside.ToString(),
            capturedPixels = $"{capture.Width}x{capture.Height}",
            isolatedFrames,
            renderers = await RendererCountAsync(zone),
            hostRequests = requests.Select(e => $"{e.Decision} {e.ResourceContext} {Shorten(e.Uri)}"),
            proxyAttempts = run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}"),
            remoteConnections = run.Remote.Connections,
        });

        Assert.True(height >= 100, $"The frame is {height}px tall; the picture was not laid out.");
        Assert.True(inside.IsGreen, $"The picture area is {inside}, not green.");
        Assert.False(outside.IsGreen, $"The area beside the picture is {outside}; the capture does not show the frame content.");
        Assert.Empty(run.Remote.Requests);
        Assert.Equal(0, run.Remote.Connections);
        Assert.Equal(0, run.ProxySink.Connections);
        if (model == FrameModel.SameProcess)
        {
            Assert.Equal(0, isolatedFrames);
            Assert.Single(requests, e => e.Uri == source && e.Decision == Decision.ServedLocally);
        }
        else
        {
            Assert.Equal(1, isolatedFrames);
            Assert.Empty(requests);
        }
    }

    /// <summary>
    /// 受信任頁面自己向主機取得圖片、建立 blob: 網址交給郵件框架：不論框架在哪個程序，
    /// 不透明來源的沙箱框架都不能載入受信任頁面建立的 blob: 網址，因此這條路不可行。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Blob_url_created_by_the_trusted_page_does_not_load_in_a_sandboxed_frame(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        ReaderSession session = await OpenAsync(zone, model, BlobTrustedPageCsp);
        string url = zone.Policy.RegisterEmbedded(NewToken(), "green.png", GreenPicture, "image/png");

        // 受信任頁面自己的請求是頂層文件的請求，一定經過主機的請求處理常式
        JsonElement created = await zone.DevTools.CallAsync("Runtime.evaluate", new
        {
            expression = $"fetch('{url}').then(response => response.blob()).then(blob => URL.createObjectURL(blob))",
            awaitPromise = true,
            returnByValue = true,
        });
        string blob = created.GetProperty("result").GetProperty("value").GetString() ?? string.Empty;
        await session.ShowAsync("m1", $"<img src=\"{blob}\" width=\"200\" height=\"100\" style=\"display:block\">", BlobMessageCsp);
        await session.WaitForFrameLoadedAsync("m1");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);

        (double left, double top, _, _) = await session.FrameRectAsync("m1");
        Hsv inside = (await CaptureAsync(zone, $"process-model-blob-{model}")).At(left + 8 + 100, top + 8 + 50);
        IReadOnlyList<ConsoleEntry> console = zone.DevTools.ConsoleEntries;
        EvidenceFile.Append(Evidence, new
        {
            kind = "fact",
            fact = "blob-url",
            model = model.ToString(),
            blob,
            fetchedThroughHost = zone.Log.Snapshot().Any(e => e.Uri == url && e.Decision == Decision.ServedLocally),
            inside = inside.ToString(),
            isolatedFrames = await IsolatedFrameTargetsAsync(zone),
            proxyAttempts = run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}"),
            console = console.Select(entry => $"{entry.Level}: {Shorten(entry.Text)}"),
        });

        Assert.StartsWith("blob:" + zone.Origin + "/", blob, StringComparison.Ordinal);
        Assert.Contains(zone.Log.Snapshot(), e => e.Uri == url && e.Decision == Decision.ServedLocally);
        Assert.Contains(console, entry => entry.Text.Contains("Not allowed to load local resource: " + blob, StringComparison.Ordinal));
        Assert.False(inside.IsGreen, $"The blob picture rendered ({inside}).");
        Assert.Equal(0, run.ProxySink.Connections);
    }

    /// <summary>
    /// 框架高度由 frame-sizing 依內容決定（受信任頁面先插入框架、完成排版後才指定 srcdoc）。
    /// 兩種配置的高度相同；框架載入後都不會因寬度改變而重新計算高度，閱讀頁因此在寬度改變後重建框架文件。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Frame_height_follows_the_message_content(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        ReaderSession session = await OpenAsync(zone, model);
        string csp = MessageCsp(zone, model, NewToken());

        await session.ShowAsync("short", "<p>一行</p>", csp);
        await session.ShowAsync("tall", "<div style=\"height:1500px\">很長的郵件</div>", csp);
        await session.ShowAsync("wrapping", WrappingParagraph, csp);
        foreach (string id in new[] { "short", "tall", "wrapping" })
        {
            await session.WaitForFrameLoadedAsync(id);
        }

        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
        double shortHeight = (await session.FrameRectAsync("short")).Height;
        double tallHeight = (await session.FrameRectAsync("tall")).Height;
        double wrappingHeight = (await session.FrameRectAsync("wrapping")).Height;

        // 瀏覽器本身：直接建立的框架（不經過閱讀頁的重建）載入後縮窄，高度維持不變
        string document = JsonSerializer.Serialize(FrameDocument(WrappingParagraph, csp, zone.Origin));
        await zone.ExecuteScriptAsync($$"""
            (() => {
              window.manualLoaded = false;
              const holder = document.createElement('div');
              holder.id = 'manual-holder';
              document.getElementById('thread').append(holder);
              const frame = document.createElement('iframe');
              frame.setAttribute('sandbox', '');
              holder.append(frame);
              frame.style.cssText = 'display:block;width:100%;height:auto;border:0;frame-sizing:content-height';
              frame.getBoundingClientRect();
              frame.addEventListener('load', () => { window.manualLoaded = true; }, { once: true });
              frame.srcdoc = {{document}};
            })()
            """);
        var waited = Stopwatch.StartNew();
        while (await zone.ExecuteScriptAsync("window.manualLoaded") != "true")
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(20), "The manually created frame did not load.");
            await Task.Delay(50, CancellationToken);
        }

        await Task.Delay(500, CancellationToken);
        const string ManualHeight = "document.querySelector('#manual-holder iframe').getBoundingClientRect().height";
        double manualHeight = (await zone.EvaluateAsync(ManualHeight)).GetDouble();
        await zone.ExecuteScriptAsync("document.getElementById('thread').style.width = '300px'");
        await Task.Delay(1000, CancellationToken);
        double manualNarrowedHeight = (await zone.EvaluateAsync(ManualHeight)).GetDouble();

        // 閱讀頁：框架寬度改變並穩定後重建框架文件，高度依新的寬度決定
        await session.WaitForFrameLoadedAsync("wrapping");
        double narrowedHeight = (await session.FrameRectAsync("wrapping")).Height;
        await zone.ExecuteScriptAsync("document.getElementById('thread').style.width = ''; document.getElementById('manual-holder').remove()");
        EvidenceFile.Append(Evidence, new
        {
            kind = "fact",
            fact = "frame-sizing",
            model = model.ToString(),
            shortHeight,
            tallHeight,
            wrappingHeight,
            manualFrameHeight = manualHeight,
            manualFrameHeightAfterNarrowingTo300px = manualNarrowedHeight,
            readerPageFrameHeightAfterNarrowingTo300px = narrowedHeight,
            isolatedFrames = await IsolatedFrameTargetsAsync(zone),
        });

        Assert.InRange(shortHeight, 20, 70);
        Assert.InRange(tallHeight, 1500, 1600);
        Assert.InRange(wrappingHeight, 300, 700);
        Assert.InRange(manualHeight, 300, 700);
        Assert.Equal(manualHeight, manualNarrowedHeight);
        Assert.True(narrowedHeight > wrappingHeight * 1.4, $"The reader page did not rebuild the narrowed frame ({wrappingHeight}px before, {narrowedHeight}px after).");
    }

    /// <summary>
    /// 在插入框架之前就指定 srcdoc（原型最初的做法）時，同一程序的框架高度正確；獨立程序的框架在取得寬度之前就排版，
    /// 高度依幾乎為零的寬度或尚未有內容的文件決定（實測為 1 像素或每個字一行），之後不再修正。
    /// 閱讀頁因此先插入框架、完成排版後才指定 srcdoc。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Frame_document_assigned_before_insertion_is_sized_wrongly_only_in_an_isolated_frame(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        await OpenAsync(zone, model);
        string csp = MessageCsp(zone, model, NewToken());
        string documents = JsonSerializer.Serialize(new[] { "<p>一行</p>", WrappingParagraph }.Select(html => FrameDocument(html, csp, zone.Origin)));
        await zone.ExecuteScriptAsync($$"""
            (() => {
              window.earlyLoaded = 0;
              for (const doc of {{documents}}) {
                const frame = document.createElement('iframe');
                frame.setAttribute('sandbox', '');
                frame.className = 'early';
                frame.addEventListener('load', () => { window.earlyLoaded++; }, { once: true });
                frame.srcdoc = doc;
                document.getElementById('thread').append(frame);
              }
            })()
            """);
        var waited = Stopwatch.StartNew();
        while (await zone.ExecuteScriptAsync("window.earlyLoaded") != "2")
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(20), "The frames did not load.");
            await Task.Delay(50, CancellationToken);
        }

        await Task.Delay(500, CancellationToken);
        JsonElement heights = await zone.EvaluateAsync("[...document.querySelectorAll('iframe.early')].map(f => f.getBoundingClientRect().height)");
        double shortHeight = heights[0].GetDouble();
        double wrappingHeight = heights[1].GetDouble();
        EvidenceFile.Append(Evidence, new { kind = "fact", fact = "frame-sizing-srcdoc-before-insertion", model = model.ToString(), shortHeight, wrappingHeight });

        bool shortCorrect = shortHeight is >= 20 and <= 70;
        bool wrappingCorrect = wrappingHeight is >= 300 and <= 700;
        Assert.Equal(model == FrameModel.SameProcess, shortCorrect);
        Assert.Equal(model == FrameModel.SameProcess, wrappingCorrect);
    }

    /// <summary>
    /// 使用者在框架內按下連結：主機收到 FrameNavigationStarting，網址完整、IsUserInitiated 為真，主機政策取消它。
    /// 受信任頁面的 frame-src 'none' 會在主機取消之前先擋下導覽，並把框架文件換成錯誤頁（郵件內容消失）；
    /// frame-src 允許連結來源時，只有主機的取消在作用，框架內容保持不變。target=_blank 的連結由沙箱擋下，主機收不到任何事件。
    /// </summary>
    [Theory]
    [MemberData(nameof(ModelsAndFrameSource))]
    public async Task Link_click_inside_the_frame_reaches_the_host_as_a_user_initiated_navigation(FrameModel model, bool frameSourceNone)
    {
        WebZone zone = await ZoneAsync(model);
        string landing = $"{run.Remote.RemoteOrigin}/landing";
        string popup = $"{run.Remote.RemoteOrigin}/popup";
        ReaderSession session = await OpenAsync(zone, model, frameSource: frameSourceNone ? null : run.Remote.RemoteOrigin);
        string csp = MessageCsp(zone, model, NewToken());
        HostEventRecorder recorder = await HostEventRecorder.AttachAsync(zone);
        try
        {
            await session.ShowAsync("link", $"<a href=\"{landing}\" style=\"display:block;width:300px;height:60px;background:#efe\">外部連結</a>", csp);
            await session.ShowAsync("blank", $"<a href=\"{popup}\" target=\"_blank\" style=\"display:block;width:300px;height:60px;background:#eef\">新視窗連結</a>", csp);
            await session.WaitForFrameLoadedAsync("link");
            await session.WaitForFrameLoadedAsync("blank");
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            await zone.ExecuteScriptAsync(
                "window.frameLoads = {}; for (const f of document.querySelectorAll('iframe')) { window.frameLoads[f.dataset.messageId] = 0; f.addEventListener('load', () => window.frameLoads[f.dataset.messageId]++); }");
            (double left, double top, _, double heightBefore) = await session.FrameRectAsync("link");
            recorder.Take();
            zone.DevTools.ClearConsole();
            run.ProxySink.Reset();

            int linkAttempts = await ClickInsideFrameAsync(zone, left + 20, top + 20);
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            List<HostEvent> link = recorder.Take();
            IReadOnlyList<string> linkProxy = [.. run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}")];
            IReadOnlyList<string> linkConsole = [.. zone.DevTools.ConsoleEntries.Select(entry => Shorten(entry.Text))];
            double heightAfter = (await session.FrameRectAsync("link")).Height;
            zone.DevTools.ClearConsole();
            run.ProxySink.Reset();

            (double blankLeft, double blankTop, _, _) = await session.FrameRectAsync("blank");
            int blankAttempts = await ClickInsideFrameAsync(zone, blankLeft + 20, blankTop + 20);
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            List<HostEvent> blank = recorder.Take();
            IReadOnlyList<string> blankConsole = [.. zone.DevTools.ConsoleEntries.Select(entry => Shorten(entry.Text))];
            JsonElement loads = await zone.EvaluateAsync("window.frameLoads");
            EvidenceFile.Append(Evidence, new
            {
                kind = "fact",
                fact = "link-click",
                model = model.ToString(),
                trustedPageFrameSource = frameSourceNone ? "'none'" : "remote origin",
                linkAttempts,
                link,
                linkProxy,
                linkConsole,
                heightBefore,
                heightAfter,
                blankAttempts,
                blank,
                blankProxy = run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}"),
                blankConsole,
                frameLoads = loads.GetRawText(),
            });

            HostEvent starting = Assert.Single(link, e => e.Event == "FrameNavigationStarting");
            Assert.Equal(landing, starting.Uri);
            Assert.True(starting.IsUserInitiated);
            Assert.True(starting.Cancelled);
            Assert.DoesNotContain(link, e => e.Event is "NavigationStarting" or "NewWindowRequested");
            HostEvent completed = Assert.Single(link, e => e.Event == "FrameNavigationCompleted");
            if (frameSourceNone)
            {
                Assert.Contains(linkConsole, text => text.Contains("violates the following Content Security Policy directive: \"frame-src 'none'\"", StringComparison.Ordinal));
                Assert.Equal(1, loads.GetProperty("link").GetInt32());
            }
            else
            {
                Assert.Equal("success=False status=OperationCanceled", completed.Detail);
                Assert.Equal(0, loads.GetProperty("link").GetInt32());
                Assert.Equal(heightBefore, heightAfter);
            }

            Assert.Empty(blank);
            Assert.Contains(blankConsole, text => text.Contains("'allow-popups'", StringComparison.Ordinal));
            Assert.Equal(0, loads.GetProperty("blank").GetInt32());
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
        }
        finally
        {
            await recorder.DetachAsync();
        }
    }

    /// <summary>
    /// 主機若另外訂閱第一層框架自己的 CoreWebView2Frame.NavigationStarting、卻沒有在那裡取消，
    /// CoreWebView2.FrameNavigationStarting 中的取消就不再生效：導覽繼續進行，框架內容被換掉。
    /// 同時使用兩個事件時，兩處都必須取消。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Frame_level_navigation_handler_that_does_not_cancel_overrides_the_cancellation(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        string landing = $"{run.Remote.RemoteOrigin}/landing";
        ReaderSession session = await OpenAsync(zone, model, frameSource: run.Remote.RemoteOrigin);
        HostEventRecorder recorder = await HostEventRecorder.AttachAsync(zone, watchFrames: true);
        try
        {
            await session.ShowAsync("link", $"<a href=\"{landing}\" style=\"display:block;width:300px;height:60px;background:#efe\">外部連結</a>", MessageCsp(zone, model, NewToken()));
            await session.WaitForFrameLoadedAsync("link");
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            await zone.ExecuteScriptAsync("window.frameLoads = 0; document.querySelector('iframe').addEventListener('load', () => window.frameLoads++)");
            (double left, double top, _, _) = await session.FrameRectAsync("link");
            recorder.Take();
            zone.Log.Clear();
            zone.DevTools.ClearConsole();
            run.ProxySink.Reset();

            await ClickInsideFrameAsync(zone, left + 20, top + 20);
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            List<HostEvent> events = recorder.Take();
            int frameLoads = (await zone.EvaluateAsync("window.frameLoads")).GetInt32();
            IReadOnlyList<SecurityEvent> requests = [.. zone.Log.Snapshot().Where(e => e.Kind == SecurityEventKind.Request)];
            EvidenceFile.Append(Evidence, new
            {
                kind = "fact",
                fact = "frame-level-handler-overrides-cancel",
                model = model.ToString(),
                events,
                frameLoads,
                hostRequests = requests.Select(e => $"{e.Decision} {e.ResourceContext} {Shorten(e.Uri)}"),
                proxyAttempts = run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}"),
                console = zone.DevTools.ConsoleEntries.Select(entry => Shorten(entry.Text)),
            });

            HostEvent starting = Assert.Single(events, e => e.Event == "FrameNavigationStarting");
            Assert.True(starting.Cancelled);
            HostEvent frameLevel = Assert.Single(events, e => e.Event == "Frame.NavigationStarting");
            Assert.Equal(landing, frameLevel.Uri);
            Assert.False(frameLevel.Cancelled);
            Assert.DoesNotContain(events, e => e.Detail == "success=False status=OperationCanceled");
            Assert.Equal(1, frameLoads);
            // 框架的導覽請求由瀏覽器程序發出，即使框架在獨立程序也經過主機的請求處理常式（子資源請求則不會）
            Assert.Contains(requests, e => e.Uri == landing && e.ResourceContext == "Document" && e.Decision == Decision.Denied);
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
        }
        finally
        {
            await recorder.DetachAsync();
        }
    }

    /// <summary>
    /// 沒有使用者動作的導覽：meta refresh 被沙箱擋下，主機收不到事件；郵件內巢狀 iframe 的導覽以
    /// FrameNavigationStarting（IsUserInitiated 為假）抵達主機並被取消。兩種程序配置相同。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Navigations_without_a_user_gesture_reach_the_host_as_not_user_initiated(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        ReaderSession session = await OpenAsync(zone, model);
        string csp = MessageCsp(zone, model, NewToken());
        string refresh = $"{run.Remote.RemoteOrigin}/refresh";
        string nested = $"{run.Remote.RemoteOrigin}/nested";
        HostEventRecorder recorder = await HostEventRecorder.AttachAsync(zone);
        try
        {
            await session.ShowAsync("refresh", $"<meta http-equiv=\"refresh\" content=\"0;url={refresh}\"><p>自動重新整理</p>", csp);
            await session.ShowAsync("nested", $"<iframe src=\"{nested}\"></iframe>", csp);
            await session.WaitForFrameLoadedAsync("refresh");
            await session.WaitForFrameLoadedAsync("nested");
            await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
            List<HostEvent> events = recorder.Take();
            IReadOnlyList<string> console = [.. zone.DevTools.ConsoleEntries.Select(entry => Shorten(entry.Text))];
            EvidenceFile.Append(Evidence, new
            {
                kind = "fact",
                fact = "automatic-navigation",
                model = model.ToString(),
                events,
                console,
                proxyAttempts = run.ProxySink.Requests.Select(r => $"{r.Method} {r.Target}"),
            });

            Assert.DoesNotContain(events, e => e.Uri == refresh);
            Assert.Contains(console, text => text.Contains("Refused to execute the redirect", StringComparison.Ordinal));
            HostEvent nestedNavigation = Assert.Single(events, e => e.Event == "FrameNavigationStarting" && e.Uri == nested);
            Assert.False(nestedNavigation.IsUserInitiated);
            Assert.True(nestedNavigation.Cancelled);
            Assert.Empty(run.Remote.Requests);
            Assert.Equal(0, run.Remote.Connections);
        }
        finally
        {
            await recorder.DetachAsync();
        }
    }

    /// <summary>
    /// 框架內按右鍵：AreDefaultContextMenusEnabled 為真時主機收到 ContextMenuRequested（主機一律設定 Handled，不顯示瀏覽器的選單），
    /// 這個設定要到下一次導覽才生效；設定為假時事件完全不觸發。
    /// </summary>
    [Theory]
    [MemberData(nameof(Models))]
    public async Task Right_click_inside_the_frame_raises_the_host_context_menu_event(FrameModel model)
    {
        WebZone zone = await ZoneAsync(model);
        string link = $"{run.Remote.RemoteOrigin}/context";
        var menus = new ConcurrentQueue<ContextMenuRecord>();
        void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
        {
            // 一律由主機處理，這台共用桌面上絕不顯示瀏覽器的選單
            try
            {
                menus.Enqueue(ContextMenuRecord.From(args));
            }
            finally
            {
                args.Handled = true;
            }
        }

        await zone.Host.Invoke(() =>
        {
            zone.Host.CoreWebView2.ContextMenuRequested += OnContextMenuRequested;
            zone.Host.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        });
        var results = new Dictionary<string, ContextMenuRecord?>(StringComparer.Ordinal);
        string source;
        try
        {
            (ReaderSession session, source) = await ShowContextSampleAsync(zone, model, link);
            (double left, double top, _, _) = await session.FrameRectAsync("m1");
            results["trusted-page-card-header"] = await RightClickAsync(zone, menus, 300, 20, insideFrame: false);
            results["frame-blank"] = await RightClickAsync(zone, menus, left + 400, top + 238, insideFrame: true);
            await DoubleClickInsideFrameAsync(zone, left + 60, top + 28);
            results["frame-selection"] = await RightClickAsync(zone, menus, left + 60, top + 28, insideFrame: true);
            results["frame-link"] = await RightClickAsync(zone, menus, left + 20, top + 68, insideFrame: true);
            results["frame-image"] = await RightClickAsync(zone, menus, left + 108, top + 138, insideFrame: true);

            await zone.Host.Invoke(() => zone.Host.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false);
            (session, _) = await ShowContextSampleAsync(zone, model, link);
            (left, top, _, _) = await session.FrameRectAsync("m1");
            results["disabled-frame-blank"] = await RightClickAsync(zone, menus, left + 400, top + 238, insideFrame: true);
            results["disabled-trusted-page-card-header"] = await RightClickAsync(zone, menus, 300, 20, insideFrame: false);
        }
        finally
        {
            await zone.Host.Invoke(() =>
            {
                zone.Host.CoreWebView2.ContextMenuRequested -= OnContextMenuRequested;
                zone.Host.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            });
        }

        EvidenceFile.Append(Evidence, new { kind = "fact", fact = "context-menu", model = model.ToString(), results });

        ContextMenuRecord header = Assert.IsType<ContextMenuRecord>(results["trusted-page-card-header"]);
        Assert.Equal("Page", header.Kind);
        Assert.StartsWith(zone.Origin + "/index.html", header.FrameUri, StringComparison.Ordinal);
        // 實測連受信任頁面本身也回報 false，主機只能以 FrameUri 判斷是不是郵件框架
        Assert.All(results.Values.OfType<ContextMenuRecord>(), record => Assert.False(record.IsRequestedForMainFrame));
        ContextMenuRecord blank = Assert.IsType<ContextMenuRecord>(results["frame-blank"]);
        Assert.Equal("Page", blank.Kind);
        Assert.Equal("about:srcdoc", blank.FrameUri);
        ContextMenuRecord selection = Assert.IsType<ContextMenuRecord>(results["frame-selection"]);
        Assert.Equal("SelectedText", selection.Kind);
        Assert.Equal("SelectMe", selection.SelectionText?.Trim());
        ContextMenuRecord linkMenu = Assert.IsType<ContextMenuRecord>(results["frame-link"]);
        Assert.Equal(link, linkMenu.LinkUri);
        Assert.Equal("about:srcdoc", linkMenu.FrameUri);
        ContextMenuRecord image = Assert.IsType<ContextMenuRecord>(results["frame-image"]);
        Assert.Equal("Image", image.Kind);
        // 權杖網址與 data: 網址的圖片都不回報來源網址
        Assert.Null(image.SourceUri);
        TestContext.Current.TestOutputHelper?.WriteLine($"image displayed from {Shorten(source)}");
        Assert.Null(results["disabled-frame-blank"]);
        Assert.Null(results["disabled-trusted-page-card-header"]);
    }

    [Fact(Explicit = true)]
    public Task Measure_newsletter_with_30_inline_images() => MeasureAsync("newsletter-30-images", (zone, model) =>
    {
        string token = NewToken();
        return [("newsletter", ProcessModelMail.Newsletter((name, png) => Inline(zone, model, token, name, png)), MessageCsp(zone, model, token))];
    });

    [Fact(Explicit = true)]
    public Task Measure_very_large_and_deeply_nested_message() => MeasureAsync("large-deep-document", (zone, model) =>
        [("huge", AttackCorpus.LargeDeepDocument(), MessageCsp(zone, model, NewToken()))]);

    [Fact(Explicit = true)]
    public Task Measure_thread_of_100_messages() => MeasureAsync("thread-100-messages", (zone, model) =>
    [
        .. Enumerable.Range(0, 100).Select(index =>
        {
            string token = NewToken();
            return ($"m{index}", ProcessModelMail.ThreadMessage(index, (name, png) => Inline(zone, model, token, name, png)), MessageCsp(zone, model, token));
        }),
    ]);

    private async Task MeasureAsync(string scenario, Func<WebZone, FrameModel, IReadOnlyList<(string Id, string Html, string Csp)>> build)
    {
        var results = new List<(FrameModel Model, double LoadedMs, double StallMs, double PrivateMb, int Renderers)>();
        for (int attempt = 1; attempt <= Runs; attempt++)
        {
            // 兩種配置交替執行，避免冷啟動或機器負載只影響其中一種；每次都是全新的瀏覽器，記憶體才可以互相比較
            foreach (FrameModel model in Enum.GetValues<FrameModel>())
            {
                WebZone zone = await run.CreateReaderZoneAsync(
                    $"measure-{scenario}-{model}-{attempt}".ToLowerInvariant(), isolateSandboxedFrames: model == FrameModel.IsolatedInlined, blackHoleProxy: true);
                try
                {
                    ReaderSession session = await OpenAsync(zone, model);
                    await Task.Delay(1000, CancellationToken);
                    BrowserMemory before = BrowserProcesses.Measure(zone.Host.UserDataFolder);
                    IReadOnlyList<(string Id, string Html, string Csp)> messages = build(zone, model);
                    long htmlCharacters = messages.Sum(message => (long)message.Html.Length);

                    (TimeSpan loaded, TimeSpan stall, int probes) = await ShowAllAndMeasureAsync(session, zone, messages);
                    await Task.Delay(1000, CancellationToken);
                    BrowserMemory after = BrowserProcesses.Measure(zone.Host.UserDataFolder);
                    int renderers = await RendererCountAsync(zone);
                    int environmentProcesses = await zone.Host.Invoke(() => zone.Host.Environment.GetProcessInfos().Count);
                    string runtime = await zone.Host.Invoke(() => zone.Host.Environment.BrowserVersionString);
                    int served = zone.Log.Snapshot().Count(e => e.Kind == SecurityEventKind.Request && e.Decision == Decision.ServedLocally);

                    Assert.Empty(run.Remote.Requests);
                    Assert.Equal(0, run.Remote.Connections);
                    results.Add((model, loaded.TotalMilliseconds, stall.TotalMilliseconds, after.PrivateBytes / 1048576.0, renderers));
                    EvidenceFile.Append(Evidence, new
                    {
                        kind = "measurement",
                        scenario,
                        model = model.ToString(),
                        attempt,
                        runtime,
                        frames = messages.Count,
                        htmlCharacters,
                        loadedMs = Math.Round(loaded.TotalMilliseconds),
                        worstStallMs = Math.Round(stall.TotalMilliseconds),
                        probes,
                        privateMbBefore = Math.Round(before.PrivateBytes / 1048576.0, 1),
                        privateMbAfter = Math.Round(after.PrivateBytes / 1048576.0, 1),
                        workingSetMbAfter = Math.Round(after.WorkingSet / 1048576.0, 1),
                        processesByCommandLine = after.Processes,
                        environmentProcesses,
                        renderers,
                        servedByHost = served,
                    });
                }
                finally
                {
                    await zone.DisposeAsync();
                }

                Assert.Empty(WebViewTestRun.CleanupProblems(zone));
            }
        }

        foreach (FrameModel model in Enum.GetValues<FrameModel>())
        {
            var mine = results.Where(result => result.Model == model).ToList();
            EvidenceFile.Append(Evidence, new
            {
                kind = "summary",
                scenario,
                model = model.ToString(),
                runs = mine.Count,
                loadedMs = Summary(mine.Select(result => result.LoadedMs)),
                worstStallMs = Summary(mine.Select(result => result.StallMs)),
                privateMb = Summary(mine.Select(result => result.PrivateMb)),
                renderers = Summary(mine.Select(result => (double)result.Renderers)),
            });
        }
    }

    /// <summary>
    /// 以一則 showThread 送出所有郵件（全部展開），同時每 25 毫秒要求受信任頁面執行一小段指令碼（計算已載入的框架），
    /// 直到所有框架都載入。傳回從送出到最後一個框架載入的時間，以及受信任頁面最慢的一次回應。
    /// </summary>
    private static async Task<(TimeSpan Loaded, TimeSpan Stall, int Probes)> ShowAllAndMeasureAsync(
        ReaderSession session, WebZone zone, IReadOnlyList<(string Id, string Html, string Csp)> messages)
    {
        var total = Stopwatch.StartNew();
        await session.ShowThreadAsync(messages.Select(message => ReaderCards.Frame(message.Id, message.Html, message.Csp)));
        TimeSpan worst = TimeSpan.Zero;
        int probes = 0;
        while (true)
        {
            var probe = Stopwatch.StartNew();
            int loaded = (await zone.EvaluateAsync(LoadedFramesScript)).GetInt32();
            worst = probe.Elapsed > worst ? probe.Elapsed : worst;
            probes++;
            if (loaded >= messages.Count)
            {
                return (total.Elapsed, worst, probes);
            }

            if (total.Elapsed > TimeSpan.FromMinutes(2))
            {
                throw new TimeoutException($"Only {loaded} of {messages.Count} message frames loaded within two minutes.");
            }

            await Task.Delay(25);
        }
    }


    private static object Summary(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        return new { median = Math.Round(sorted[sorted.Length / 2], 1), max = Math.Round(sorted[^1], 1), all = sorted.Select(value => Math.Round(value, 1)) };
    }

    private async Task<WebZone> ZoneAsync(FrameModel model) =>
        model == FrameModel.SameProcess ? run.ConfinedReader : await run.GetIsolatedConfinedReaderAsync();

    /// <summary>
    /// 載入受信任頁面，之後收集到的證據只屬於接下來顯示的郵件。每種配置換上比較時使用的受信任頁面政策
    /// （兩者都是 frame-src 'none'）；指定 <paramref name="frameSource"/> 時，frame-src 'none' 換成只允許該來源。
    /// </summary>
    private async Task<ReaderSession> OpenAsync(WebZone zone, FrameModel model, string? trustedPageCsp = null, string? frameSource = null)
    {
        zone.ResetEvidence(run.Remote);
        string csp = trustedPageCsp ?? (model == FrameModel.IsolatedInlined ? InlinedTrustedPageCsp : ReaderProtocol.SameProcessTrustedPageCsp);
        zone.Policy.TransformDocument = html =>
        {
            string page = ReaderProtocol.ReplaceTrustedPageCsp(html, csp);
            return frameSource is null ? page : ReplaceOnce(page, "frame-src 'none'", "frame-src " + frameSource);
        };

        ReaderSession session = await ReaderSession.OpenAsync(zone);
        // 點擊若沒有進到框架、而是落在受信任頁面的 iframe 元素上，受信任頁面會收到這些事件
        await zone.ExecuteScriptAsync(
            "window.parentPointerEvents = 0; for (const type of ['mousedown', 'contextmenu']) document.addEventListener(type, () => window.parentPointerEvents++, true)");
        zone.Log.Clear();
        zone.DevTools.ClearConsole();
        run.Remote.Reset();
        run.ProxySink.Reset();
        return session;
    }

    private async Task<(ReaderSession Session, string Source)> ShowContextSampleAsync(WebZone zone, FrameModel model, string link)
    {
        // 這個設定在下一次導覽才生效，所以每次改變設定後都重新載入受信任頁面
        ReaderSession session = await OpenAsync(zone, model);
        string token = NewToken();
        string source = Inline(zone, model, token, "green.png", GreenPicture);
        // 框架內：文字 y = 8～48，連結 y = 48～88，圖片 y = 88～188，空白 y = 188～288
        string html =
            "<p style=\"margin:0;font:32px/40px sans-serif\">SelectMe 其他文字</p>" +
            $"<a href=\"{link}\" style=\"display:block;width:300px;height:40px;background:#efe\">右鍵連結</a>" +
            $"<img src=\"{source}\" width=\"200\" height=\"100\" style=\"display:block\">" +
            "<div style=\"height:100px\"></div>";
        await session.ShowAsync("m1", html, MessageCsp(zone, model, token));
        await session.WaitForFrameLoadedAsync("m1");
        await SampleEvidence.SettleAsync(zone, run.Remote, CancellationToken, run.ProxySink);
        return (session, source);
    }

    private static string ReplaceOnce(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return index >= 0
            ? string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length))
            : throw new InvalidOperationException($"'{oldValue}' was not found in the trusted page.");
    }

    private static string NewToken() => Guid.NewGuid().ToString("N");

    private static string Inline(WebZone zone, FrameModel model, string token, string name, byte[] png) =>
        model == FrameModel.SameProcess ? zone.Policy.RegisterEmbedded(token, name, png, "image/png") : ProcessModelMail.DataUri(png);

    private static string MessageCsp(WebZone zone, FrameModel model, string token) =>
        model == FrameModel.SameProcess ? ReaderProtocol.MessageCsp(zone.Origin, token) : InlinedMessageCsp;

    /// <summary>與受信任頁面組出的框架文件相同的結構：政策、來源資訊政策、允許上層量測內容高度的宣告，然後才是郵件內容。</summary>
    private static string FrameDocument(string html, string csp, string embedderOrigin) =>
        "<!doctype html><html><head>" +
        $"<meta http-equiv=\"Content-Security-Policy\" content=\"{EscapeAttribute(csp)}\">" +
        "<meta name=\"referrer\" content=\"no-referrer\">" +
        $"<meta name=\"responsive-embedded-sizing\" content=\"allow-origins={EscapeAttribute(embedderOrigin)}\">" +
        "</head><body>" + html + "</body></html>";

    private static string EscapeAttribute(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string Shorten(string text) => text.Length <= 160 ? text : text[..160] + "…";

    /// <summary>DevTools 協定看到的跨程序 iframe 數量；框架與受信任頁面在同一個程序時為 0。</summary>
    private static async Task<int> IsolatedFrameTargetsAsync(WebZone zone)
    {
        JsonElement targets = await zone.DevTools.CallAsync("Target.getTargets");
        return targets.GetProperty("targetInfos").EnumerateArray().Count(target => target.GetProperty("type").GetString() == "iframe");
    }

    private static Task<int> RendererCountAsync(WebZone zone) =>
        zone.Host.Invoke(() => zone.Host.Environment.GetProcessInfos().Count(info => info.Kind == CoreWebView2ProcessKind.Renderer));

    /// <summary>
    /// 以 DevTools 協定在框架內的一點送出滑鼠事件，直到事件真的進入框架為止，傳回嘗試次數。
    /// 實測中這類合成事件有時會落在受信任頁面的 iframe 元素上而不是框架內容（兩種程序配置都可能）；
    /// 受信任頁面收到事件就代表沒有進入框架，稍候重送。不使用作業系統的輸入，也不會取得焦點。
    /// </summary>
    private static async Task<int> DeliverInsideFrameAsync(WebZone zone, Func<Task> send)
    {
        for (int attempt = 1; attempt <= 6; attempt++)
        {
            await zone.ExecuteScriptAsync("window.parentPointerEvents = 0");
            await send();
            await Task.Delay(200);
            if (await zone.ExecuteScriptAsync("window.parentPointerEvents") == "0")
            {
                return attempt;
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("Synthesized mouse input never reached the message frame.");
    }

    private static Task<int> ClickInsideFrameAsync(WebZone zone, double x, double y) =>
        DeliverInsideFrameAsync(zone, () => MouseAsync(zone, x, y, "left", clickCount: 1));

    /// <summary>連按兩下左鍵選取一個字。</summary>
    private static Task<int> DoubleClickInsideFrameAsync(WebZone zone, double x, double y) =>
        DeliverInsideFrameAsync(zone, async () =>
        {
            await MouseAsync(zone, x, y, "left", clickCount: 1);
            await MouseAsync(zone, x, y, "left", clickCount: 2);
        });

    private static async Task MouseAsync(WebZone zone, double x, double y, string button, int clickCount)
    {
        int buttons = button == "right" ? 2 : 1;
        await zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
        await zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button, buttons, clickCount });
        await zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button, buttons = 0, clickCount });
    }

    /// <summary>按一下滑鼠右鍵並等待主機的右鍵選單事件；兩秒內沒有事件時傳回 null。</summary>
    private static async Task<ContextMenuRecord?> RightClickAsync(WebZone zone, ConcurrentQueue<ContextMenuRecord> menus, double x, double y, bool insideFrame)
    {
        if (insideFrame)
        {
            await DeliverInsideFrameAsync(zone, async () =>
            {
                menus.Clear();
                await MouseAsync(zone, x, y, "right", clickCount: 1);
            });
        }
        else
        {
            menus.Clear();
            await MouseAsync(zone, x, y, "right", clickCount: 1);
        }

        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(2))
        {
            if (menus.TryDequeue(out ContextMenuRecord? record))
            {
                return record;
            }

            await Task.Delay(20);
        }

        return null;
    }

    /// <summary>擷取 WebView 自己的畫面（不是螢幕），存一份到證據資料夾，並換算成可以用 CSS 座標取樣的像素。</summary>
    private static async Task<Capture> CaptureAsync(WebZone zone, string evidenceName)
    {
        double innerWidth = (await zone.EvaluateAsync("window.innerWidth")).GetDouble();
        return await zone.Host.InvokeAsync(async () =>
        {
            using var stream = new MemoryStream();
            await zone.Host.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            byte[] png = stream.ToArray();
            string directory = Path.Combine(AppContext.BaseDirectory, "evidence");
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, evidenceName.ToLowerInvariant() + ".png"), png);

            BitmapFrame frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            byte[] buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            return new Capture(buffer, pixels.PixelWidth, pixels.PixelHeight, pixels.PixelWidth / innerWidth);
        });
    }

    /// <summary>WebView 畫面的像素（BGRA），以 CSS 座標乘上縮放比例取樣。</summary>
    private sealed record Capture(byte[] Bgra, int Width, int Height, double Scale)
    {
        /// <summary>以指定點為中心的 5×5 實體像素平均顏色。</summary>
        public Hsv At(double cssX, double cssY)
        {
            int centerX = (int)Math.Round(cssX * Scale);
            int centerY = (int)Math.Round(cssY * Scale);
            int red = 0, green = 0, blue = 0, count = 0;
            for (int y = Math.Max(0, centerY - 2); y <= Math.Min(Height - 1, centerY + 2); y++)
            {
                for (int x = Math.Max(0, centerX - 2); x <= Math.Min(Width - 1, centerX + 2); x++)
                {
                    int offset = ((y * Width) + x) * 4;
                    blue += Bgra[offset];
                    green += Bgra[offset + 1];
                    red += Bgra[offset + 2];
                    count++;
                }
            }

            return count == 0
                ? throw new ArgumentOutOfRangeException(nameof(cssX), $"({cssX}, {cssY}) is outside the captured {Width}x{Height} pixels.")
                : Hsv.From(red / count, green / count, blue / count);
        }
    }

    /// <summary>
    /// 色相、飽和度、明度。顯示器有色彩描述檔時像素值會被轉換，因此只比較色相落在綠色範圍、而且顏色夠鮮明，不比較確切的值。
    /// </summary>
    private sealed record Hsv(int Red, int Green, int Blue, double Hue, double Saturation, double Value)
    {
        public bool IsGreen => Hue is >= 100 and <= 140 && Saturation >= 0.6 && Value >= 0.5;

        public static Hsv From(int red, int green, int blue)
        {
            double r = red / 255.0, g = green / 255.0, b = blue / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double delta = max - Math.Min(r, Math.Min(g, b));
            double hue = delta == 0 ? 0
                : max == r ? 60 * ((g - b) / delta % 6)
                : max == g ? 60 * (((b - r) / delta) + 2)
                : 60 * (((r - g) / delta) + 4);
            return new Hsv(red, green, blue, hue < 0 ? hue + 360 : hue, max == 0 ? 0 : delta / max, max);
        }

        public override string ToString() => $"rgb({Red},{Green},{Blue}) hue {Hue:F0} saturation {Saturation:F2} value {Value:F2}";
    }

    /// <summary>主機收到的導覽或新視窗事件：網址、是否由使用者動作引起，以及經過主機政策處理後是否已取消。</summary>
    public sealed record HostEvent(string Event, string Uri, bool? IsUserInitiated, bool? Cancelled, string? Detail);

    /// <summary>
    /// 記錄主機收到的導覽、框架導覽、新視窗與框架導覽完成事件。只記錄，不改變任何決定：
    /// 主機政策的處理常式先登記，這裡看到的取消狀態就是政策的決定。
    /// 第一層框架自己的 CoreWebView2Frame.NavigationStarting 預設不訂閱：實測訂閱它（而且不在那裡取消）會讓
    /// CoreWebView2.FrameNavigationStarting 中的取消失效，記錄本身就會改變結果。
    /// </summary>
    private sealed class HostEventRecorder
    {
        private readonly WebZone _zone;
        private readonly bool _watchFrames;
        private readonly ConcurrentQueue<HostEvent> _events = new();
        private volatile bool _active = true;

        private HostEventRecorder(WebZone zone, bool watchFrames)
        {
            _zone = zone;
            _watchFrames = watchFrames;
        }

        public static async Task<HostEventRecorder> AttachAsync(WebZone zone, bool watchFrames = false)
        {
            var recorder = new HostEventRecorder(zone, watchFrames);
            await zone.Host.Invoke(() =>
            {
                CoreWebView2 core = zone.Host.CoreWebView2;
                core.NavigationStarting += recorder.OnNavigationStarting;
                core.FrameNavigationStarting += recorder.OnFrameNavigationStarting;
                core.FrameNavigationCompleted += recorder.OnFrameNavigationCompleted;
                core.NewWindowRequested += recorder.OnNewWindowRequested;
                core.FrameCreated += recorder.OnFrameCreated;
            });
            return recorder;
        }

        public Task DetachAsync() => _zone.Host.Invoke(() =>
        {
            _active = false;
            CoreWebView2 core = _zone.Host.CoreWebView2;
            core.NavigationStarting -= OnNavigationStarting;
            core.FrameNavigationStarting -= OnFrameNavigationStarting;
            core.FrameNavigationCompleted -= OnFrameNavigationCompleted;
            core.NewWindowRequested -= OnNewWindowRequested;
            core.FrameCreated -= OnFrameCreated;
        });

        /// <summary>取出到目前為止的事件並清空。</summary>
        public List<HostEvent> Take()
        {
            var taken = new List<HostEvent>();
            while (_events.TryDequeue(out HostEvent? entry))
            {
                taken.Add(entry);
            }

            return taken;
        }

        private void Add(HostEvent entry)
        {
            if (_active)
            {
                _events.Enqueue(entry);
            }
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args) =>
            Add(new HostEvent("NavigationStarting", args.Uri, args.IsUserInitiated, args.Cancel, null));

        private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args) =>
            Add(new HostEvent("FrameNavigationStarting", args.Uri, args.IsUserInitiated, args.Cancel, null));

        private void OnFrameNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args) =>
            Add(new HostEvent("FrameNavigationCompleted", string.Empty, null, null, $"success={args.IsSuccess} status={args.WebErrorStatus}"));

        private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args) =>
            Add(new HostEvent("NewWindowRequested", args.Uri, args.IsUserInitiated, args.Handled, null));

        private void OnFrameCreated(object? sender, CoreWebView2FrameCreatedEventArgs args)
        {
            if (_watchFrames)
            {
                args.Frame.NavigationStarting += (_, navigation) =>
                    Add(new HostEvent("Frame.NavigationStarting", navigation.Uri, navigation.IsUserInitiated, navigation.Cancel, null));
            }
        }
    }

    /// <summary>主機在右鍵選單事件中拿到的內容資訊。</summary>
    public sealed record ContextMenuRecord(
        string Kind,
        bool IsRequestedForMainFrame,
        string PageUri,
        string FrameUri,
        string? LinkUri,
        string? LinkText,
        string? SelectionText,
        string? SourceUri,
        string Location)
    {
        public static ContextMenuRecord From(CoreWebView2ContextMenuRequestedEventArgs args)
        {
            CoreWebView2ContextMenuTarget target = args.ContextMenuTarget;
            return new ContextMenuRecord(
                target.Kind.ToString(),
                target.IsRequestedForMainFrame,
                Shorten(target.PageUri),
                Shorten(target.FrameUri),
                target.HasLinkUri ? target.LinkUri : null,
                target.HasLinkText ? target.LinkText : null,
                target.HasSelection ? target.SelectionText : null,
                target.HasSourceUri ? Shorten(target.SourceUri) : null,
                $"{args.Location.X},{args.Location.Y}");
        }
    }
}
