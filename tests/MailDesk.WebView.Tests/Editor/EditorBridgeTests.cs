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
        Paragraph(),
        Signature("7", "王小明\n範例公司"));

    [Fact]
    public async Task Document_set_by_the_host_reads_back_identical()
    {
        EditorSession editor = await OpenAsync();
        JsonObject doc = RichDocument();

        await editor.SetDocumentAsync(doc.DeepClone());
        JsonElement content = await editor.RequestContentAsync();

        Assert.True(SameDocument(content.GetProperty("doc"), doc), content.GetProperty("doc").GetRawText());
        Assert.Equal(editor.Revision, content.GetProperty("revision").GetInt64());
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task Change_made_in_the_page_arrives_with_the_next_revision_as_a_user_change()
    {
        EditorSession editor = await OpenAsync();
        await editor.SetDocumentAsync(Document(Paragraph(Text("開頭"))));
        long revision = editor.Revision;
        await editor.PlaceCaretAsync("開頭", 2);

        await editor.TypeAsync("x");

        JsonElement changed = await editor.WaitForAsync(m => BridgeInbox.IsType(m, "changed") && m.GetProperty("revision").GetInt64() > revision, "the document change");
        Assert.Equal(revision + 1, changed.GetProperty("revision").GetInt64());
        Assert.Equal("user", changed.GetProperty("origin").GetString());
        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "開頭x", "the typed text");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("開頭x")))), doc.GetRawText());
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task Editor_rejects_and_reports_stale_foreign_unknown_and_malformed_host_messages()
    {
        EditorSession editor = await OpenAsync();
        JsonObject original = Document(Paragraph(Text("原本")));
        await editor.SetDocumentAsync(original.DeepClone());
        long current = editor.Revision;
        string id = editor.Id;
        JsonObject Message(string type, long? revision, string? session = null)
        {
            var message = new JsonObject { ["type"] = type, ["session"] = session ?? id };
            if (revision is long value)
            {
                message["revision"] = value;
            }

            return message;
        }

        (JsonNode Message, string Reason)[] cases =
        [
            (With(Message("setDocument", current), "doc", Document(Paragraph(Text("過期")))), "stale-revision"),
            (With(Message("importHtml", current), "html", "<p>過期</p>"), "stale-revision"),
            (With(Message("runCommand", current - 1), "command", "toggleBold"), "stale-revision"),
            (With(Message("runCommand", current + 5), "command", "toggleBold"), "invalid-payload"),
            (With(Message("setDocument", current + 1, "another-session-0000"), "doc", Document(Paragraph(Text("別人")))), "wrong-session"),
            (Message("executeScript", current + 1), "unknown-type"),
            (With(Message("setDocument", current + 1), "doc", Document(new JsonObject { ["type"] = "script", ["text"] = "alert(1)" })), "invalid-payload"),
            (With(Message("setDocument", current + 1), "doc", Document(Paragraph(Text("x", new JsonObject { ["type"] = "highlight" })))), "invalid-payload"),
            (With(Message("setDocument", current + 1), "doc", new JsonObject { ["type"] = "paragraph" }), "invalid-payload"),
            (With(Message("setDocument", current + 1), "doc", Document(Paragraph(), Signature("1", "甲"), Signature("2", "乙"))), "invalid-payload"),
            (With(With(Message("runCommand", current), "command", "setLink"), "args", new JsonObject { ["href"] = "javascript:alert(1)" }), "invalid-payload"),
            (With(Message("runCommand", current), "command", "deleteEverything"), "invalid-payload"),
            (With(Message("runCommand", current), "command", "expandQuote"), "invalid-payload"),
            (With(With(Message("requestContent", current), "requestId", "r1"), "extra", true), "invalid-payload"),
            (With(Message("setLocked", current), "locked", true), "invalid-payload"),
            (JsonValue.Create("just a string"), "invalid-payload"),
        ];

        int answered = 0;
        foreach ((JsonNode message, string reason) in cases)
        {
            await editor.PostAsync(message);
            int expected = ++answered;
            await editor.WaitForAsync(_ => editor.RejectionsByEditor.Count >= expected, $"rejection {expected} ({reason})");
            Assert.Equal(reason, editor.RejectionsByEditor[expected - 1]);
        }

        JsonElement content = await editor.RequestContentAsync();
        Assert.True(SameDocument(content.GetProperty("doc"), original), content.GetProperty("doc").GetRawText());
        Assert.Equal(current, editor.Revision);
        Assert.Empty(editor.RejectedByHost);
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
            chrome.webview.postMessage({ type: 'saveFile', session: '{{id}}', path: 'C:\\x' });
            chrome.webview.postMessage({ type: 'changed', session: 'another-session-0000', revision: {{current + 1}}, origin: 'user' });
            chrome.webview.postMessage({ type: 'changed', session: '{{id}}', revision: {{current}}, origin: 'user' });
            chrome.webview.postMessage({ type: 'content', session: '{{id}}', requestId: 'r1', revision: {{current}}, doc: { type: 'doc', content: [{ type: 'script', text: 'x' }] }, html: '', text: '', userText: '', unfilledVariables: 0 });
            chrome.webview.postMessage({ type: 'content', session: '{{id}}', requestId: 'r1', revision: {{current}}, doc: { type: 'doc', content: [{ type: 'paragraph', content: [{ type: 'text', text: 'x', marks: [{ type: 'link', attrs: { href: 'javascript:alert(1)' } }] }] }] }, html: '', text: '', userText: '', unfilledVariables: 0 });
            chrome.webview.postMessage({ type: 'selection', session: '{{id}}', focused: true, marks: ['blink'], color: null, size: null, align: null, blocks: [], link: null, canUndo: false, canRedo: false, inVariable: false });
            chrome.webview.postMessage({ type: 'imagePasted', session: '{{id}}', name: 'x.svg', mimeType: 'image/svg+xml', data: 'PHN2Zz4=' });
            chrome.webview.postMessage(42);
            """);
        await run.Editor.Inbox.WaitForAsync(m => m.ValueKind == JsonValueKind.Number, "the injected messages to arrive");

        Assert.Equal(
            ["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "invalid-payload", "invalid-payload", "invalid-payload", "invalid-payload"],
            editor.RejectedByHost.Select(rejection => rejection.Reason));
    }

    [Theory]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":6,"origin":"user"}""", null)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":5,"origin":"host"}""", "stale-revision")]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":6,"origin":"page"}""", "invalid-payload")]
    [InlineData("""{"type":"selection","session":"0123456789abcdef","focused":false,"marks":["bold","textColor"],"color":"c2","size":null,"align":"left","blocks":["paragraph"],"link":null,"canUndo":true,"canRedo":false,"inVariable":false}""", null)]
    [InlineData("""{"type":"selection","session":"0123456789abcdef","focused":false,"marks":[],"color":"red","size":null,"align":null,"blocks":[],"link":null,"canUndo":false,"canRedo":false,"inVariable":false}""", "invalid-payload")]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":5,"doc":{"type":"doc","content":[{"type":"image","attrs":{"src":"https://example.com/x.png"}}]},"html":"","text":"","userText":"","unfilledVariables":0}""", "invalid-payload")]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":5,"doc":{"type":"doc","content":[{"type":"paragraph","attrs":{"style":"color:red"}}]},"html":"","text":"","userText":"","unfilledVariables":0}""", "invalid-payload")]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":5,"doc":{"type":"doc","content":[{"type":"forwardHeader","attrs":{"title":"t","rows":[]}}]},"html":"","text":"","userText":"","unfilledVariables":0}""", "invalid-payload")]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":5,"doc":{"type":"doc","content":[{"type":"paragraph"}]},"html":"","text":"","userText":"","unfilledVariables":0}""", null)]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":4,"doc":{"type":"doc","content":[{"type":"paragraph"}]},"html":"","text":"","userText":"","unfilledVariables":0}""", "stale-revision")]
    [InlineData("""{"type":"pasteReport","session":"0123456789abcdef","flattenedTables":1,"droppedImages":-1,"droppedElements":0}""", "invalid-payload")]
    [InlineData("""{"type":"rejected","session":"0123456789abcdef","reason":"composing","rejectedType":null}""", null)]
    [InlineData("""{"type":"focusLeave","session":"0123456789abcdef","direction":"next"}""", null)]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","debug":true}""", "invalid-payload")]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r2","revision":5,"from":1,"to":3,"text":"ab","whole":false}""", null)]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r2","revision":4,"from":1,"to":3,"text":"ab","whole":false}""", "stale-revision")]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r2","revision":5,"from":3,"to":1,"text":"ab","whole":false}""", "invalid-payload")]
    [InlineData("""{"type":"composition","session":"0123456789abcdef","composing":true}""", null)]
    [InlineData("""{"type":"composition","session":"0123456789abcdef","composing":true,"text":"x"}""", "invalid-payload")]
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
