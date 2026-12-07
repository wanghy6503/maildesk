using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.WebView.Tests.Harness;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.ComposeHosting;

/// <summary>
/// 以建置後的真實編輯器頁面驗證主機：初始化、設定文件、讀取內容、匯入 HTML、內嵌圖片的顯示來源、主題 token 的過濾、
/// 組字中的重試、快捷鍵經過命令系統下發，以及右鍵選單。
/// </summary>
public sealed class ComposeBuiltEditorTests
{
    private const string Evidence = "compose-editor.jsonl";

    private const string Document = """
        {"type":"doc","content":[
          {"type":"paragraph","content":[{"type":"text","text":"你好，"},{"type":"text","text":"世界","marks":[{"type":"bold"}]}]},
          {"type":"paragraph","content":[{"type":"text","text":"second line"}]}
        ]}
        """;

    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_built_editor_initializes_and_a_document_round_trips_through_its_serializer() => ComposeWindow.RunAsync(
        async w =>
        {
            ComposeEditorStatus set = await w.Editor.SetDocumentAsync(Document, Token);
            ComposeEditorContentResult read = await w.Editor.RequestContentAsync(Token);
            ServedRequest[] served = [.. w.Requests.Where(request => request.Uri.StartsWith(ComposeBrowser.Origin, StringComparison.Ordinal) && !request.Uri.EndsWith("/favicon.ico", StringComparison.Ordinal))];

            EvidenceFile.Append(Evidence, new { check = "built editor round trip", set, read.Status, read.Content, served = served.Select(request => new { request.Uri, request.Status }) });
            Assert.Equal(ComposeEditorStatus.Applied, set);
            Assert.Equal(ComposeEditorStatus.Applied, read.Status);
            ComposeEditorContent content = read.Content!;
            Assert.Equal(1, content.Revision);
            Assert.Contains("你好，<strong>世界</strong>", content.Html, StringComparison.Ordinal);
            Assert.StartsWith("<div dir=\"auto\">", content.Html, StringComparison.Ordinal);
            Assert.Equal("你好，世界\nsecond line", content.Text.TrimEnd('\n'));
            Assert.Equal(content.Text, content.UserText);
            JsonNode document = JsonNode.Parse(content.DocumentJson)!;
            Assert.Equal("世界", (string?)document["content"]![0]!["content"]![1]!["text"]);
            Assert.Equal([new ComposeEditorChange(1, ComposeEditorChangeOrigin.Host)], w.Changes);
            Assert.All(served, request => Assert.Equal(200, request.Status));
            Assert.Contains(served, request => request.Uri.Contains("/assets/", StringComparison.Ordinal) && request.Uri.EndsWith(".js", StringComparison.Ordinal));
        },
        assets: ComposeWindow.BuiltEditor);

    [Fact]
    public Task Importing_html_replaces_the_document_and_reports_the_conversion() => ComposeWindow.RunAsync(
        async w =>
        {
            List<ComposeEditorReport> reports = [];
            w.Editor.ContentReported += (_, report) => reports.Add(report);

            ComposeEditorStatus imported = await w.Editor.ImportHtmlAsync("<p>imported <b>text</b></p><script>window.ran = 1</script><p><img src=\"https://remote.example.com/a.png\"></p>", Token);
            ComposeEditorContentResult read = await w.Editor.RequestContentAsync(Token);

            EvidenceFile.Append(Evidence, new { check = "import html", imported, reports, read.Content?.Html });
            Assert.Equal(ComposeEditorStatus.Applied, imported);
            ComposeEditorReport report = Assert.Single(reports);
            Assert.Equal(ComposeEditorReportKind.Import, report.Kind);
            Assert.Contains("imported <strong>text</strong>", read.Content!.Html, StringComparison.Ordinal);
            Assert.DoesNotContain("script", read.Content.Html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("remote.example.com", read.Content.Html, StringComparison.Ordinal);
            Assert.Empty(w.Remote.Requests);
        },
        assets: ComposeWindow.BuiltEditor);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_spelling_check_preference_reaches_the_editor(bool spellcheck) => ComposeWindow.RunAsync(
        async w =>
        {
            string attribute = (await w.EvaluateJsonAsync("document.querySelector('.ProseMirror').getAttribute('spellcheck')")).GetString()!;

            Assert.Equal(spellcheck ? "true" : "false", attribute);
        },
        assets: ComposeWindow.BuiltEditor,
        spellcheck: spellcheck);

    [Fact]
    public Task Inline_images_are_shown_from_the_image_host() => ComposeWindow.RunAsync(
        async w =>
        {
            const string WithImage = """
                {"type":"doc","content":[
                  {"type":"paragraph","content":[{"type":"text","text":"logo:"}]},
                  {"type":"image","attrs":{"cid":"logo@example.com","alt":"logo","width":null,"height":null}}
                ]}
                """;
            Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync(WithImage, Token));
            string before = await w.EvaluateAsync("document.querySelector('.ProseMirror img') === null");

            w.Editor.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["logo@example.com"] = ComposeEditorImage.FromBytes(Pixel) });
            await w.WaitForScriptAsync("(() => { const i = document.querySelector('.ProseMirror img'); return i !== null && i.complete && i.naturalWidth === 1; })()", "the inline image is shown");
            string source = (await w.EvaluateJsonAsync("document.querySelector('.ProseMirror img').src")).GetString()!;
            ComposeEditorContentResult read = await w.Editor.RequestContentAsync(Token);

            EvidenceFile.Append(Evidence, new { check = "inline image source", before, source, html = read.Content?.Html });
            Assert.Equal("true", before);
            Assert.StartsWith($"https://{ComposeBrowser.ImageHostName}/{w.View.Session}/", source, StringComparison.Ordinal);
            Assert.Contains("cid:logo@example.com", read.Content!.Html, StringComparison.Ordinal);
            Assert.DoesNotContain(ComposeBrowser.ImageHostName, read.Content.Html, StringComparison.Ordinal);
        },
        assets: ComposeWindow.BuiltEditor);

    [Fact]
    public Task Theme_tokens_are_filtered_and_follow_theme_changes() => ComposeWindow.RunAsync(
        async w =>
        {
            ThemeService theme = w.Theme!;
            AppearanceSettings original = theme.Settings;
            try
            {
                theme.Apply(original with { Theme = ThemePreference.Light });
                await ComposeWindow.WaitUntilAsync(() => w.Editor.IsReady, "the editor stays ready");
                string light = theme.CssVariables["--md-surface-content"];
                await w.WaitForScriptAsync($"document.documentElement.style.getPropertyValue('--md-surface-content') === '{light}'", "the light surface token");
                string motion = await w.EvaluateAsync("document.documentElement.style.getPropertyValue('--md-motion-duration-fast')");
                int applied = int.Parse(await w.EvaluateAsync("document.documentElement.style.length"), System.Globalization.CultureInfo.InvariantCulture);

                theme.Apply(original with { Theme = ThemePreference.Dark });
                string dark = theme.CssVariables["--md-surface-content"];
                await w.WaitForScriptAsync($"document.documentElement.style.getPropertyValue('--md-surface-content') === '{dark}'", "the dark surface token");
                string darkAttribute = await w.EvaluateAsync("document.documentElement.dataset.theme");

                int motionTokens = theme.CssVariables.Keys.Count(name => name.StartsWith("--md-motion-", StringComparison.Ordinal));
                EvidenceFile.Append(Evidence, new { check = "theme tokens", light, dark, motion, applied, total = theme.CssVariables.Count, motionTokens, darkAttribute, losses = w.Losses });
                Assert.NotEqual(light, dark);
                Assert.Equal("\"\"", motion);
                Assert.True(motionTokens > 0, "The theme is expected to provide motion tokens that the host must filter out.");
                Assert.Equal(ComposeEditorAppearance.FilterTokens(theme.CssVariables).Count, applied);
                Assert.Equal("\"dark\"", darkAttribute);
                Assert.Empty(w.Losses);
                Assert.DoesNotContain(w.Logger.Entries, entry => entry.Message.Contains("InitializationRejected", StringComparison.Ordinal) || entry.Message.Contains("EditorRejected", StringComparison.Ordinal));
            }
            finally
            {
                theme.Apply(original);
            }
        },
        assets: ComposeWindow.BuiltEditor,
        useTheme: true);

    [Fact]
    public Task A_command_sent_while_the_input_method_is_composing_is_retried_until_composition_ends() => ComposeWindow.RunAsync(
        async w =>
        {
            Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"前後"}]}]}""", Token));
            await FocusEditorAsync(w);
            await w.DevToolsAsync("Input.imeSetComposition", new { text = "ㄓ", selectionStart = 1, selectionEnd = 1 });
            await w.WaitForScriptAsync("document.querySelector('.ProseMirror').textContent.includes('ㄓ')", "the composition shows");

            Task<ComposeEditorStatus> bold = w.Editor.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
            await w.WaitForScriptAsync("window.__commands.length >= 3", "the command is retried while composing", 5000);
            bool pendingWhileComposing = !bold.IsCompleted;
            await w.DevToolsAsync("Input.insertText", new { text = "中" });
            ComposeEditorStatus result = await bold;

            // 組字確定時編輯器的修訂可能比重送時主機知道的新：那一次以過期結束，交回呼叫端，再送一次就會執行
            ComposeEditorStatus final = result == ComposeEditorStatus.StaleRevision ? await w.Editor.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token) : result;
            int attempts = int.Parse(await w.EvaluateAsync("window.__commands.length"), System.Globalization.CultureInfo.InvariantCulture);
            ComposeEditorContentResult read = await w.Editor.RequestContentAsync(Token);

            EvidenceFile.Append(Evidence, new { check = "command while composing", pendingWhileComposing, result, final, attempts, text = read.Content?.Text });
            Assert.True(pendingWhileComposing);
            Assert.True(result is ComposeEditorStatus.Applied or ComposeEditorStatus.StaleRevision, result.ToString());
            Assert.Equal(ComposeEditorStatus.Applied, final);
            Assert.True(attempts >= 3, $"Expected the command to be retried while composing, but it was sent {attempts} times.");
            Assert.Contains("中", read.Content!.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("ㄓ", read.Content.Text, StringComparison.Ordinal);
        },
        assets: ComposeWindow.BuiltEditor);

    [Fact]
    public Task Format_shortcuts_reach_the_editor_through_the_command_system_and_editing_keys_do_not() => ComposeWindow.RunAsync(
        async w =>
        {
            List<string> executed = [];
            var registry = new CommandRegistry(
            [
                new CommandDefinition("test.bold", "Bold", "Test", null, CommandScope.Compose, CommandTargetKind.None),
                new CommandDefinition("test.markUnread", "Mark unread", "Test", null, CommandScope.Window, CommandTargetKind.None),
            ]);
            registry.Bind("test.bold", target =>
            {
                executed.Add("test.bold");
                _ = w.Editor.RunCommandAsync(ComposeEditorCommand.ToggleBold);
            });
            registry.Bind("test.markUnread", target => executed.Add("test.markUnread"));
            var settings = new ShortcutSettings
            {
                CustomBindings = new Dictionary<string, IReadOnlyList<string>> { ["test.bold"] = ["Ctrl+B"], ["test.markUnread"] = ["Ctrl+B"] },
            };
            var resolver = new ShortcutResolver(
                new ShortcutService(registry, new InMemoryShortcutSettingsStore(settings)),
                new CommandDispatcher(registry, new EmptyCommandContext()),
                TimeProvider.System);
            w.View.AttachShortcuts(resolver, () => false, _ => { });
            w.View.AttachShortcuts(resolver, () => false, _ => { });
            List<string> reported = [];
            w.Region.AcceleratorKeyPressed += (_, e) => reported.Add($"{e.Modifiers}+{e.Key}:{e.Handled}");
            await InstrumentCommandsAsync(w);
            nint browser = BrowserWindowKeys.Find(w.Window, "Chrome_WidgetWin_1");
            Assert.NotEqual(0, browser);

            using (BrowserWindowKeys.HoldModifiers(0x11))
            {
                BrowserWindowKeys.Press(browser, 'B');
                await ComposeWindow.WaitUntilAsync(() => executed.Count > 0, "the shortcut is resolved");
                BrowserWindowKeys.Press(browser, 'C');
                await ComposeWindow.WaitUntilAsync(() => reported.Count >= 2, "the editing key is reported");
            }

            await w.WaitForScriptAsync("window.__commands.length === 1", "the format command reaches the editor");
            string commands = await w.EvaluateAsync("JSON.stringify(window.__commands)");

            EvidenceFile.Append(Evidence, new { check = "format shortcut", executed, reported, commands, foreground = BrowserWindowKeys.IsForeground(w.Window) });
            Assert.Equal(["test.bold"], executed);
            Assert.Equal("\"[\\\"toggleBold\\\"]\"", commands);
            Assert.False(BrowserWindowKeys.IsForeground(w.Window));
        },
        assets: ComposeWindow.BuiltEditor);

    [Fact]
    public Task The_editor_context_menu_keeps_only_editing_and_spelling_items() => ComposeWindow.RunAsync(
        async w =>
        {
            Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"hello wrold"}]}]}""", Token));
            JsonElement point = await w.EvaluateJsonAsync("(() => { const r = document.querySelector('.ProseMirror p').getBoundingClientRect(); return [r.left + 8, r.top + r.height / 2]; })()");

            await w.ClickAsync(new Point(point[0].GetDouble(), point[1].GetDouble()), "right");
            await ComposeWindow.WaitUntilAsync(() => !w.ContextMenus.IsEmpty, "the context menu is requested");

            string[] items = w.ContextMenus.Last();
            EvidenceFile.Append(Evidence, new { check = "editor context menu", items });
            Assert.Contains("paste", items);
            Assert.All(items, item => Assert.True(item == "-" || ComposeContextMenu.KeptNames.Contains(item), item));
        },
        assets: ComposeWindow.BuiltEditor);

    [Fact]
    public Task Files_dropped_on_the_built_editor_are_handed_over_by_path() => ComposeWindow.RunAsync(
        async w =>
        {
            string file = Path.Combine(w.Root, "report.pdf");
            await File.WriteAllTextAsync(file, "%PDF-1.7", Token);
            List<ComposeDroppedFiles> dropped = [];
            w.Editor.FilesDropped += (_, e) => dropped.Add(e);
            Assert.Equal(ComposeEditorStatus.Applied, await w.Editor.SetDocumentAsync("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"drop here"}]}]}""", Token));
            JsonElement point = await w.EvaluateJsonAsync("(() => { const r = document.querySelector('.ProseMirror p').getBoundingClientRect(); return [r.left + 8, r.top + r.height / 2]; })()");
            double x = point[0].GetDouble();
            double y = point[1].GetDouble();
            var data = new { items = Array.Empty<object>(), files = new[] { file }, dragOperationsMask = 1 };

            // 以開發者工具模擬把真實的檔案拖到編輯器上
            await w.DevToolsAsync("Input.dispatchDragEvent", new { type = "dragEnter", x, y, data });
            await w.DevToolsAsync("Input.dispatchDragEvent", new { type = "dragOver", x, y, data });
            await w.DevToolsAsync("Input.dispatchDragEvent", new { type = "drop", x, y, data });
            await ComposeWindow.WaitUntilAsync(() => dropped.Count > 0, "the dropped file is reported");

            EvidenceFile.Append(Evidence, new { check = "files dropped on the editor", paths = dropped.SelectMany(files => files.Paths) });
            Assert.Equal([file], Assert.Single(dropped).Paths);
        },
        assets: ComposeWindow.BuiltEditor);

    /// <summary>讓頁面認為自己擁有焦點並把焦點放進編輯區；只在頁面內，不取得作業系統的焦點。</summary>
    private static async Task FocusEditorAsync(ComposeWindow w)
    {
        await w.DevToolsAsync("Emulation.setFocusEmulationEnabled", new { enabled = true });
        await InstrumentCommandsAsync(w);
        await w.EvaluateAsync("""
            (() => {
              const editable = document.querySelector('.ProseMirror');
              editable.focus();
              const range = document.createRange();
              range.setStart(editable.querySelector('p').firstChild, 1);
              range.collapse(true);
              const selection = getSelection();
              selection.removeAllRanges();
              selection.addRange(range);
            })()
            """);
        await w.WaitForScriptAsync("document.activeElement === document.querySelector('.ProseMirror')", "the editor has the page focus");
    }

    /// <summary>在頁面上另外聽主機的訊息，記錄收到的命令（只是觀察，不改變編輯器的行為）。</summary>
    private static Task<string> InstrumentCommandsAsync(ComposeWindow w) => w.EvaluateAsync("""
        (() => {
          if (window.__commands) return;
          window.__commands = [];
          chrome.webview.addEventListener('message', (event) => {
            if (event.data && event.data.type === 'runCommand') window.__commands.push(event.data.command);
          });
        })()
        """);

    private sealed class EmptyCommandContext : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;
    }
}
