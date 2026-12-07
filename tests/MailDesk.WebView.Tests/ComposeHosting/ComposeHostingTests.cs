using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using MailDesk.Desktop.Compose;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.ReaderHosting;

namespace MailDesk.WebView.Tests.ComposeHosting;

/// <summary>
/// 編輯器主機在真實 WebView2 中的實測，以符合協定的測試頁驗證：信任區與資產、內容安全政策、導覽與新視窗、對外請求、
/// 內嵌圖片、拖入檔案的路徑、文件的往返，以及換草稿與卸載時的生命週期。
/// </summary>
public sealed class ComposeHostingTests
{
    private const string Evidence = "compose-host.jsonl";

    /// <summary>1×1 的 PNG。</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_editor_page_is_served_from_its_own_trust_zone_with_the_protective_headers() => ComposeWindow.RunAsync(async w =>
    {
        ServedRequest page = w.Requests.Single(request => request.Uri == $"{ComposeBrowser.Origin}/index.html?session={w.View.Session}");
        ServedRequest script = w.Requests.Single(request => request.Uri == $"{ComposeBrowser.Origin}/page.js");
        ServedRequest style = w.Requests.Single(request => request.Uri == $"{ComposeBrowser.Origin}/page.css");
        string inline = await w.EvaluateAsync("typeof window.inlineRan");
        string userData = w.Host.EnvironmentOptions.UserDataFolder;

        EvidenceFile.Append(Evidence, new { check = "editor assets and zone", page, script, style, inline, userData, arguments = w.Host.EnvironmentOptions.AdditionalBrowserArguments });
        Assert.All([page, script, style], request =>
        {
            Assert.Equal(200, request.Status);
            Assert.Equal("nosniff", request.Headers["X-Content-Type-Options"]);
            Assert.Equal("no-store", request.Headers["Cache-Control"]);
            Assert.Equal("no-referrer", request.Headers["Referrer-Policy"]);
        });
        Assert.Equal(ComposeBrowser.ContentSecurityPolicy, page.Headers["Content-Security-Policy"]);
        Assert.False(script.Headers.ContainsKey("Content-Security-Policy"));

        // 測試頁沒有宣告自己的政策；行內指令碼沒有執行，代表回應標頭的政策生效
        Assert.Equal("\"undefined\"", inline);
        Assert.Equal(Path.Combine(w.Root, "profile", "webview", "compose"), userData);
        Assert.NotEqual(ReaderBrowser.HostName, ComposeBrowser.HostName);
        Assert.Contains("--lang=zh-TW", w.Host.EnvironmentOptions.AdditionalBrowserArguments, StringComparison.Ordinal);
        Assert.Contains($"--proxy-server=\"http://127.0.0.1:{w.BlackHole.Port}\"", w.Host.EnvironmentOptions.AdditionalBrowserArguments, StringComparison.Ordinal);
    });

    [Fact]
    public Task Requests_other_than_the_editor_assets_and_registered_images_are_refused() => ComposeWindow.RunAsync(async w =>
    {
        w.Editor.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["a@example.com"] = ComposeEditorImage.FromBytes(Pixel) });
        await w.WaitForScriptAsync("document.querySelectorAll('#images img').length === 1", "the image source arrives");
        string registered = (await w.EvaluateJsonAsync("document.querySelector('#images img').src")).GetString()!;
        string token = registered.Split('/')[^1];
        string session = w.View.Session!;
        string remote = $"{w.Remote.RemoteOrigin}/pixel.gif";
        (string Url, string Method, int Status)[] probes =
        [
            ($"{ComposeBrowser.Origin}/page.css", "GET", 200),
            ($"{ComposeBrowser.Origin}/nested/data.json", "GET", 200),
            ($"{ComposeBrowser.Origin}/page.css", "POST", 403),
            ($"{ComposeBrowser.Origin}/missing.js", "GET", 403),
            ($"{ComposeBrowser.Origin}/notes.txt", "GET", 403),
            ($"{ComposeBrowser.Origin}/..%5C{TestComposePage.OutsideFileName}", "GET", 403),
            ($"{ComposeBrowser.Origin}/nested/..%2F..%2F{TestComposePage.OutsideFileName}", "GET", 403),
            ($"https://{ComposeBrowser.HostName}:8443/page.css", "GET", 403),
            ($"{ReaderBrowser.Origin}/index.html", "GET", 403),
            ($"https://other.maildesk.invalid/page.css", "GET", 403),
            ($"https://{ComposeBrowser.ImageHostName}/{session}/{token}", "GET", 200),
            ($"https://{ComposeBrowser.ImageHostName}/{session}/{token}", "POST", 403),
            ($"https://{ComposeBrowser.ImageHostName}/{session}/unknown", "GET", 403),
            ($"https://{ComposeBrowser.ImageHostName}/fedcba9876543210fedcba9876543210/{token}", "GET", 403),
            ($"https://{ComposeBrowser.ImageHostName}/{session}/{token}/extra", "GET", 403),
            (remote, "GET", 403),
        ];

        string json = JsonSerializer.Serialize(probes.Select(probe => new { url = probe.Url, method = probe.Method }));
        await w.EvaluateAsync($"window.probeResults = null; const worker = new Worker('./probe-worker.js'); worker.onmessage = (e) => window.probeResults = e.data; worker.postMessage({json});");
        await w.WaitForScriptAsync("window.probeResults !== null", "the probes finish");

        var observed = probes.Select(probe => (probe.Url, probe.Method, Observed: StatusOf(w, probe.Url, probe.Method), probe.Status)).ToList();
        EvidenceFile.Append(Evidence, new
        {
            check = "editor requests refused",
            observed = observed.Select(entry => new { entry.Url, entry.Method, entry.Observed, expected = entry.Status }),
            remoteRequests = w.Remote.Requests.Count,
            remoteConnections = w.Remote.Connections,
        });
        Assert.All(observed, entry => Assert.True(entry.Observed == entry.Status, $"{entry.Method} {entry.Url}: {entry.Observed}, expected {entry.Status}"));
        Assert.Empty(w.Remote.Requests);
        Assert.Equal(0, w.Remote.Connections);
        Assert.Contains(w.Logger.Entries, entry => entry.Message.Contains("Refused a request", StringComparison.Ordinal));
    });

    [Fact]
    public Task Navigation_new_windows_and_frame_navigation_are_refused() => ComposeWindow.RunAsync(async w =>
    {
        string remote = $"{w.Remote.RemoteOrigin}/page";
        string session = w.View.Session!;

        await w.EvaluateAsync($"location.href = '{remote}';");
        await w.EvaluateAsync($"window.openedWindow = window.open('{remote}');");
        await w.EvaluateAsync($$"""
            (() => {
              const frames = document.getElementById('frames');
              const quote = document.createElement('iframe');
              quote.setAttribute('sandbox', '');
              quote.srcdoc = '<p>quote</p>';
              frames.append(quote);
              const other = document.createElement('iframe');
              other.src = '{{remote}}';
              frames.append(other);
            })()
            """);
        await ComposeWindow.WaitUntilAsync(
            () => w.Decisions.Any(decision => decision.Kind == "frame-navigation" && decision.Uri.StartsWith(w.Remote.RemoteOrigin, StringComparison.Ordinal)),
            "the frame navigation is decided");
        await Task.Delay(500);
        string title = await w.EvaluateAsync("document.title");

        EvidenceFile.Append(Evidence, new { check = "editor navigation refused", decisions = w.Decisions.ToArray(), title });
        Assert.Contains(w.Decisions, decision => decision.Kind == "navigation" && decision.Uri.StartsWith(w.Remote.RemoteOrigin, StringComparison.Ordinal) && decision.Decision == "cancelled");
        Assert.Contains(w.Decisions, decision => decision.Kind == "new-window" && decision.Decision == "refused");
        Assert.Contains(w.Decisions, decision => decision.Kind == "frame-navigation" && decision.Uri.StartsWith(w.Remote.RemoteOrigin, StringComparison.Ordinal) && decision.Decision == "cancelled");
        Assert.Contains(w.Decisions, decision => decision.Kind == "frame-navigation" && decision.Uri.StartsWith("about:srcdoc", StringComparison.Ordinal) && decision.Decision == "allowed");
        Assert.Equal("\"compose host test page\"", title);
        Assert.Equal(session, w.View.Session);
        Assert.Empty(w.Losses);
        Assert.Empty(w.Remote.Requests);
    });

    [Fact]
    public Task Only_registered_images_in_a_supported_format_are_shown() => ComposeWindow.RunAsync(async w =>
    {
        string file = Path.Combine(w.Root, "inline.png");
        await File.WriteAllBytesAsync(file, Pixel, Token);
        w.Editor.SetImageSources(new Dictionary<string, ComposeEditorImage>
        {
            ["bytes@example.com"] = ComposeEditorImage.FromBytes(Pixel),
            ["file@example.com"] = ComposeEditorImage.FromFile(file),
            ["text@example.com"] = ComposeEditorImage.FromBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()),
            ["missing@example.com"] = ComposeEditorImage.FromFile(Path.Combine(w.Root, "missing.png")),
        });
        await w.WaitForScriptAsync("[...document.querySelectorAll('#images img')].length === 4 && [...document.querySelectorAll('#images img')].every(i => i.complete)", "the images load or fail");
        JsonElement widths = await w.EvaluateJsonAsync("Object.fromEntries([...document.querySelectorAll('#images img')].map(i => [i.dataset.cid, i.naturalWidth]))");
        string firstAddress = (await w.EvaluateJsonAsync("document.querySelector('img[data-cid=\"bytes@example.com\"]').src")).GetString()!;
        ServedRequest served = w.Requests.Last(request => request.Uri == firstAddress);

        // 換一份登記之後，先前的網址不再有效（以不使用快取的請求再取一次；文件自己的圖片快取不會再發出請求）
        w.Editor.SetImageSources(new Dictionary<string, ComposeEditorImage>());
        await w.WaitForScriptAsync("document.querySelectorAll('#images img').length === 0", "the image sources are replaced");
        await w.EvaluateAsync($"new Worker('./probe-worker.js').postMessage([{{ url: '{firstAddress}', method: 'GET' }}]);");
        await ComposeWindow.WaitUntilAsync(() => w.Requests.Count(request => request.Uri == firstAddress) == 2, "the old address is requested again");
        ServedRequest again = w.Requests.Last(request => request.Uri == firstAddress);

        EvidenceFile.Append(Evidence, new { check = "inline images", widths, served, again });
        Assert.Equal(1, widths.GetProperty("bytes@example.com").GetInt32());
        Assert.Equal(1, widths.GetProperty("file@example.com").GetInt32());
        Assert.Equal(0, widths.GetProperty("text@example.com").GetInt32());
        Assert.Equal(0, widths.GetProperty("missing@example.com").GetInt32());
        Assert.StartsWith($"https://{ComposeBrowser.ImageHostName}/{w.View.Session}/", firstAddress, StringComparison.Ordinal);
        Assert.Equal(200, served.Status);
        Assert.Equal("image/png", served.Headers["Content-Type"]);
        Assert.Equal("nosniff", served.Headers["X-Content-Type-Options"]);
        Assert.Equal(403, again.Status);
    });

    [Fact]
    public Task Dropped_files_are_handed_over_by_path() => ComposeWindow.RunAsync(async w =>
    {
        string first = Path.Combine(w.Root, "report.pdf");
        string second = Path.Combine(w.Root, "notes 中文.txt");
        await File.WriteAllTextAsync(first, "%PDF-1.7", Token);
        await File.WriteAllTextAsync(second, "notes", Token);
        List<ComposeDroppedFiles> dropped = [];
        w.Editor.FilesDropped += (_, e) => dropped.Add(e);

        // 以開發者工具把真實的檔案放進檔案欄位（與拖放一樣得到帶路徑的檔案物件），頁面以附加物件送出
        using JsonDocument document = JsonDocument.Parse(await w.DevToolsAsync("DOM.getDocument", new { depth = 0 }));
        int root = document.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
        using JsonDocument input = JsonDocument.Parse(await w.DevToolsAsync("DOM.querySelector", new { nodeId = root, selector = "#files" }));
        await w.DevToolsAsync("DOM.setFileInputFiles", new { files = new[] { first, second }, nodeId = input.RootElement.GetProperty("nodeId").GetInt32() });
        await ComposeWindow.WaitUntilAsync(() => dropped.Count > 0, "the dropped files are reported");

        EvidenceFile.Append(Evidence, new { check = "dropped files", paths = dropped.SelectMany(files => files.Paths) });
        Assert.Equal([first, second], Assert.Single(dropped).Paths);
    });

    [Fact]
    public Task A_document_round_trips_through_the_page() => ComposeWindow.RunAsync(async w =>
    {
        const string Document = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"你好 example.com"}]}]}""";

        ComposeEditorStatus set = await w.Editor.SetDocumentAsync(Document, Token);
        ComposeEditorContentResult content = await w.Editor.RequestContentAsync(Token);

        Assert.Equal(ComposeEditorStatus.Applied, set);
        Assert.Equal(ComposeEditorStatus.Applied, content.Status);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Document), JsonNode.Parse(content.Content!.DocumentJson)));
        Assert.Equal(1, w.Editor.Revision);
        Assert.Equal([new ComposeEditorChange(1, ComposeEditorChangeOrigin.Host)], w.Changes);
    });

    [Fact]
    public Task Switching_drafts_reuses_the_browser_and_never_duplicates_events() => ComposeWindow.RunAsync(async w =>
    {
        var core = w.Core;
        List<string> sessions = [w.View.Session!];
        for (int draft = 0; draft < 3; draft++)
        {
            Task<ComposeEditorContentResult> pending = w.Editor.RequestContentAsync(Token);
            w.Editor.Start(ComposeEditorFormat.Html);
            Assert.Equal(ComposeEditorStatus.PageLost, (await pending).Status);
            await ComposeWindow.WaitUntilAsync(() => w.Editor.IsReady, "the next draft is ready", 20000);
            sessions.Add(w.View.Session!);
            int changes = w.Changes.Count;
            Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[]}""", Token));
            await Task.Delay(200);
            Assert.Equal(changes + 1, w.Changes.Count);
        }

        EvidenceFile.Append(Evidence, new { check = "switching drafts", sessions, ready = w.ReadyCount, changes = w.Changes.Count });
        Assert.Same(core, w.Core);
        Assert.Equal(4, sessions.Distinct().Count());
        Assert.Equal(4, w.ReadyCount);
        Assert.Equal(3, w.Changes.Count);
        Assert.Empty(w.Losses);
    });

    [Fact]
    public Task Unloading_the_region_ends_pending_requests_and_loading_it_again_starts_a_new_page() => ComposeWindow.RunAsync(async w =>
    {
        string session = w.View.Session!;

        // 頁面先不回應，移除網頁區時請求一定還在等待；否則頁面可能在卸載之前就回覆
        await w.EvaluateAsync("window.hold = true");
        Task<ComposeEditorContentResult> pending = w.Editor.RequestContentAsync(Token);

        w.Layout.Children.Remove(w.Region);

        Assert.Equal(ComposeEditorStatus.PageLost, (await pending).Status);
        Assert.Equal([ComposeEditorPageLossReason.Unloaded], w.Losses);
        Assert.False(w.Editor.IsReady);

        w.Layout.Children.Add(w.Region);
        await ComposeWindow.WaitUntilAsync(() => w.Editor.IsReady, "the editor is ready again", 20000);

        Assert.NotEqual(session, w.View.Session);
        Assert.Equal(2, w.ReadyCount);
        Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[]}""", Token));
    });

    [Fact]
    public Task A_crashed_page_ends_pending_requests_and_is_initialized_again_in_the_same_browser() => ComposeWindow.RunAsync(async w =>
    {
        string session = w.View.Session!;
        Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[]}""", Token));
        w.Editor.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["a@example.com"] = ComposeEditorImage.FromBytes(Pixel) });
        await w.WaitForScriptAsync("document.querySelectorAll('#images img').length === 1", "the image sources arrive");
        await w.EvaluateAsync("window.hold = true");
        Task<ComposeEditorContentResult> pending = w.Editor.RequestContentAsync(Token);

        // 開發者工具的 Page.crash 讓渲染程序當掉，與真實的渲染程序結束相同
        _ = w.DevToolsAsync("Page.crash", new { });
        ComposeEditorContentResult lost = await pending;
        await ComposeWindow.WaitUntilAsync(() => w.ReadyCount == 2, "the editor is initialized again", 20000);
        await w.WaitForScriptAsync("document.querySelectorAll('#images img').length === 1", "the image sources are sent again");
        string received = await w.EvaluateAsync("JSON.stringify(window.received)");

        EvidenceFile.Append(Evidence, new { check = "renderer crash", lost.Status, losses = w.Losses, received, before = session, after = w.View.Session });
        Assert.Equal(ComposeEditorStatus.PageLost, lost.Status);
        Assert.Equal([ComposeEditorPageLossReason.ProcessFailed], w.Losses);
        Assert.NotEqual(session, w.View.Session);
        Assert.Equal("\"[\\\"init\\\",\\\"setImageSources\\\"]\"", received);
        Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[]}""", Token));
    });

    [Fact]
    public Task Leaving_the_editor_with_tab_hands_focus_to_the_compose_view() => ComposeWindow.RunAsync(async w =>
    {
        List<string> order = [];
        w.View.FocusHandOff = direction =>
        {
            order.Add($"handoff:{direction}");
            return true;
        };
        w.Editor.FocusLeft += (_, direction) => order.Add($"event:{direction}");

        await w.EvaluateAsync($"chrome.webview.postMessage({{ type: 'focusLeave', direction: 'previous', session: '{w.View.Session}' }})");
        await ComposeWindow.WaitUntilAsync(() => order.Count == 2, "the focus hand-off");

        Assert.Equal(["handoff:Previous", "event:Previous"], order);
        Assert.False(MailDesk.WebView.Tests.WebRegion.BrowserWindowKeys.IsForeground(w.Window));
    });

    [Fact]
    public Task Messages_from_the_page_that_break_the_protocol_are_ignored_and_logged() => ComposeWindow.RunAsync(async w =>
    {
        string session = w.View.Session!;
        await w.EvaluateAsync($$"""
            chrome.webview.postMessage({ type: 'changed', session: '{{session}}', revision: 1, origin: 'user', extra: 1 });
            chrome.webview.postMessage({ type: 'changed', session: 'fedcba9876543210', revision: 1, origin: 'user' });
            chrome.webview.postMessage({ type: 'navigate', session: '{{session}}' });
            chrome.webview.postMessage('not an object');
            """);
        await ComposeWindow.WaitUntilAsync(() => w.Logger.Entries.Count(entry => entry.Message.Contains("PageMessageRejected", StringComparison.Ordinal)) >= 4, "the rejections are logged");

        Assert.Empty(w.Changes);
        string[] logged = [.. w.Logger.Entries.Where(entry => entry.Message.Contains("PageMessageRejected", StringComparison.Ordinal)).Select(entry => entry.Message)];
        EvidenceFile.Append(Evidence, new { check = "invalid page messages", logged });
        Assert.Contains(logged, message => message.Contains("UnexpectedFields", StringComparison.Ordinal));
        Assert.Contains(logged, message => message.Contains("WrongSession", StringComparison.Ordinal));
        Assert.Contains(logged, message => message.Contains("UnknownType", StringComparison.Ordinal));
        Assert.Contains(logged, message => message.Contains("Malformed", StringComparison.Ordinal));
        Assert.All(w.Logger.Entries, entry => Assert.DoesNotContain(session, entry.Message, StringComparison.Ordinal));
    });

    [Fact]
    public Task The_context_menu_keeps_only_editing_and_spelling_items() => ComposeWindow.RunAsync(async w =>
    {
        JsonElement rect = await w.EvaluateJsonAsync("(() => { const t = document.getElementById('text'); t.focus(); t.select(); const r = t.getBoundingClientRect(); return [r.left + 10, r.top + 10]; })()");

        await w.ClickAsync(new Point(rect[0].GetDouble(), rect[1].GetDouble()), "right");
        await ComposeWindow.WaitUntilAsync(() => !w.ContextMenus.IsEmpty, "the context menu is requested");

        string[] items = w.ContextMenus.Last();
        EvidenceFile.Append(Evidence, new { check = "context menu", items });
        Assert.Contains("copy", items);
        Assert.Contains("paste", items);
        Assert.All(items, item => Assert.True(item == "-" || ComposeContextMenu.KeptNames.Contains(item), item));
        Assert.NotEqual("-", items[0]);
        Assert.NotEqual("-", items[^1]);
    });

    [Theory]
    [InlineData(new[] { "back", "-", "cut", "copy", "paste", "pasteAndMatchStyle", "-", "selectAll", "-", "emoji", "inspectElement" }, new[] { 2, 3, 4, 6, 7 })]
    [InlineData(new[] { "spellCheck", "spellCheck", "-", "other", "-", "cut" }, new[] { 0, 1, 2, 5 })]
    [InlineData(new[] { "saveAs", "print", "-", "inspectElement" }, new int[0])]
    public void The_context_menu_filter_keeps_the_allowed_items_and_the_separators_between_them(string[] names, int[] expected)
    {
        IReadOnlyList<int> kept = ComposeContextMenu.Kept([.. names.Select(name => (name, name == "-"))]);

        Assert.Equal(expected, kept);
    }

    private static int StatusOf(ComposeWindow w, string url, string method) =>
        w.Requests.LastOrDefault(request => request.Method == method && Same(request.Uri, url))?.Status ?? -1;

    private static bool Same(string reported, string requested) =>
        string.Equals(new Uri(reported).AbsoluteUri, new Uri(requested).AbsoluteUri, StringComparison.OrdinalIgnoreCase)
        || string.Equals(reported, requested, StringComparison.OrdinalIgnoreCase);
}
