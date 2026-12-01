using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>編輯器橋接協定在真實 WebView2 中的往返，以及雙方對不合規訊息的拒絕。</summary>
public sealed class EditorBridgeTests(WebViewTestRun run)
{
    public static JsonObject RichDocument() => Document(
        Paragraph(Text("你好，"), Text("粗體", Bold()), Text("與"), Text("斜體", Italic()), Text("，"), Text("連結", Link("https://example.com/a")), HardBreak(), Text("第二行")),
        BulletList(ListItem(Paragraph(Text("項目一"))), ListItem(Paragraph(Text("項目二")), BulletList(ListItem(Paragraph(Text("巢狀")))))),
        OrderedList(3, ListItem(Paragraph(Text("第三"))), ListItem(Paragraph(Text("第四")))),
        Blockquote(Paragraph(Text("引用的內容"))),
        Signature("work", "王小明\n範例公司"));

    [Fact]
    public async Task Document_set_by_the_host_reads_back_identical()
    {
        EditorSession editor = await OpenAsync();
        JsonObject doc = RichDocument();

        await editor.SetDocumentAsync(doc.DeepClone());
        JsonElement content = await editor.RequestContentAsync();

        Assert.True(SameDocument(content.GetProperty("doc"), doc), content.GetProperty("doc").GetRawText());
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task Change_made_in_the_page_arrives_with_the_next_revision()
    {
        EditorSession editor = await OpenAsync();
        await editor.SetDocumentAsync(Document(Paragraph(Text("開頭"))));
        long revision = editor.Revision;
        await editor.PlaceCaretAsync("開頭", 2, 3);

        await editor.TypeAsync("x");

        JsonElement changed = await editor.WaitForAsync(m => BridgeInbox.IsType(m, "documentChanged"), "the document change");
        Assert.Equal(revision + 1, changed.GetProperty("revision").GetInt64());
        Assert.True(SameDocument(changed.GetProperty("doc"), Document(Paragraph(Text("開頭x")))), changed.GetRawText());
    }

    [Fact]
    public async Task Editor_rejects_and_reports_stale_foreign_unknown_and_malformed_host_messages()
    {
        EditorSession editor = await OpenAsync();
        JsonObject original = Document(Paragraph(Text("原本")));
        await editor.SetDocumentAsync(original.DeepClone());
        long current = editor.Revision;
        string id = editor.Id;
        JsonObject Message(string type, long revision, string? session = null) =>
            new() { ["type"] = type, ["session"] = session ?? id, ["revision"] = revision };

        (JsonNode Message, string Reason)[] cases =
        [
            (With(Message("setDocument", current), "doc", Document(Paragraph(Text("過期")))), "stale-revision"),
            (With(Message("runCommand", current - 1), "command", "toggleBold"), "stale-revision"),
            (With(Message("runCommand", current + 5), "command", "toggleBold"), "invalid-payload"),
            (With(Message("setDocument", current + 1, "another-session-0000"), "doc", Document(Paragraph(Text("別人")))), "wrong-session"),
            (Message("executeScript", current + 1), "unknown-type"),
            (With(Message("setDocument", current + 1), "doc", Document(new JsonObject { ["type"] = "script", ["text"] = "alert(1)" })), "invalid-payload"),
            (With(Message("setDocument", current + 1), "doc", Document(Paragraph(Text("x", new JsonObject { ["type"] = "underline" })))), "invalid-payload"),
            (With(Message("setDocument", current + 1), "doc", new JsonObject { ["type"] = "paragraph" }), "invalid-payload"),
            (With(With(Message("runCommand", current), "command", "setLink"), "args", new JsonObject { ["href"] = "javascript:alert(1)" }), "invalid-payload"),
            (With(Message("runCommand", current), "command", "deleteEverything"), "invalid-payload"),
            (With(With(Message("requestContent", current), "requestId", "r1"), "extra", true), "invalid-payload"),
            (JsonValue.Create("just a string"), "malformed"),
        ];

        int answered = 0;
        foreach ((JsonNode message, string reason) in cases)
        {
            await editor.PostAsync(message);
            int expected = ++answered;
            await editor.WaitForAsync(_ => editor.Accepted.Count(m => BridgeInbox.IsType(m, "rejected")) >= expected, $"rejection {expected} ({reason})");
            JsonElement last = editor.Accepted.Last(m => BridgeInbox.IsType(m, "rejected"));
            Assert.Equal(reason, last.GetProperty("reason").GetString());
        }

        JsonElement content = await editor.RequestContentAsync();
        Assert.True(SameDocument(content.GetProperty("doc"), original), content.GetProperty("doc").GetRawText());
        Assert.Empty(editor.DocumentChanges);
    }

    [Fact]
    public async Task Host_rejects_editor_messages_that_break_the_protocol()
    {
        EditorSession editor = await OpenAsync();
        await editor.SetDocumentAsync(Document(Paragraph(Text("原本"))));
        long current = editor.Revision;
        string id = editor.Id;

        // 模擬編輯器頁面被破壞後送出的訊息：主機逐一拒絕
        await run.Editor.ExecuteScriptAsync($$"""
            chrome.webview.postMessage({ type: 'saveFile', session: '{{id}}', revision: {{current}}, path: 'C:\\x' });
            chrome.webview.postMessage({ type: 'documentChanged', session: 'another-session-0000', revision: {{current + 1}}, doc: { type: 'doc', content: [{ type: 'paragraph' }] } });
            chrome.webview.postMessage({ type: 'documentChanged', session: '{{id}}', revision: {{current}}, doc: { type: 'doc', content: [{ type: 'paragraph' }] } });
            chrome.webview.postMessage({ type: 'documentChanged', session: '{{id}}', revision: {{current + 1}}, doc: { type: 'doc', content: [{ type: 'script', text: 'x' }] } });
            chrome.webview.postMessage({ type: 'documentChanged', session: '{{id}}', revision: {{current + 1}}, doc: { type: 'doc', content: [{ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'link', attrs: { href: 'javascript:alert(1)' } }] }] }] } });
            chrome.webview.postMessage({ type: 'selectionChanged', session: '{{id}}', revision: {{current}}, focused: true, from: 1, to: 1, marks: ['blink'], blocks: [] });
            chrome.webview.postMessage(42);
            """);
        await run.Editor.Inbox.WaitForAsync(m => m.ValueKind == JsonValueKind.Number, "the injected messages to arrive");

        Assert.Equal(
            ["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "invalid-payload", "invalid-payload", "malformed"],
            editor.RejectedByHost.Select(rejection => rejection.Reason));
    }

    [Theory]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef","revision":6,"doc":{"type":"doc","content":[{"type":"paragraph"}]}}""", null)]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef","revision":5,"doc":{"type":"doc","content":[{"type":"paragraph"}]}}""", "stale-revision")]
    [InlineData("""{"type":"selectionChanged","session":"0123456789abcdef","revision":5,"focused":false,"from":1,"to":3,"marks":["bold"],"blocks":["paragraph"]}""", null)]
    [InlineData("""{"type":"selectionChanged","session":"0123456789abcdef","revision":4,"focused":false,"from":1,"to":3,"marks":[],"blocks":[]}""", "stale-revision")]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef","revision":6,"doc":{"type":"doc","content":[{"type":"image","attrs":{"src":"https://example.com/x.png"}}]}}""", "invalid-payload")]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef","revision":6,"doc":{"type":"doc","content":[{"type":"paragraph","attrs":{"style":"color:red"}}]}}""", "invalid-payload")]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef","revision":6,"doc":{"type":"doc","content":[{"type":"text","text":"loose"}]}}""", "invalid-payload")]
    [InlineData("""{"type":"pasteReport","session":"0123456789abcdef","revision":5,"flattenedTables":1,"droppedImages":-1}""", "invalid-payload")]
    [InlineData("""{"type":"content","session":"0123456789abcdef","revision":5,"requestId":"r1","doc":{"type":"doc","content":[]},"html":"","text":""}""", null)]
    [InlineData("""{"type":"rejected","session":"0123456789abcdef","revision":5,"reason":"composing","rejectedType":null}""", null)]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":5,"debug":true}""", "invalid-payload")]
    public void Host_side_validator_applies_the_editor_message_rules(string json, string? expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, EditorProtocol.Validate(document.RootElement, "0123456789abcdef", lastRevision: 5));
    }

    private static JsonObject With(JsonObject message, string key, JsonNode? value)
    {
        message[key] = value;
        return message;
    }

    private async Task<EditorSession> OpenAsync()
    {
        run.Editor.ResetEvidence(run.Remote);
        return await EditorSession.OpenAsync(run.Editor);
    }
}
