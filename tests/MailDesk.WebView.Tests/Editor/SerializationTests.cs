using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>文件模型到 HTML 與純文字的序列化、HTML 匯入的往返，以及具型別的簽名與引文節點。</summary>
public sealed class SerializationTests(WebViewTestRun run)
{
    private const string ExpectedPlainText =
        "你好，粗體與斜體，連結 <https://example.com/a>\n第二行\n" +
        "- 項目一\n- 項目二\n  - 巢狀\n" +
        "3. 第三\n4. 第四\n" +
        "> 引用的內容\n" +
        "\n" +
        "-- \n王小明\n範例公司";

    [Fact]
    public async Task Html_and_plain_text_are_deterministic_across_requests_and_sessions()
    {
        JsonElement first = await ContentOfAsync(EditorBridgeTests.RichDocument());
        JsonElement second = await ContentOfAsync(EditorBridgeTests.RichDocument());
        EditorSession editor = await OpenAsync(EditorBridgeTests.RichDocument());
        JsonElement repeated = await editor.RequestContentAsync();
        JsonElement again = await editor.RequestContentAsync();

        string html = first.GetProperty("html").GetString()!;
        TestContext.Current.TestOutputHelper?.WriteLine(html);
        TestContext.Current.TestOutputHelper?.WriteLine(first.GetProperty("text").GetString() ?? string.Empty);
        Assert.All([second, repeated, again], content =>
        {
            Assert.Equal(html, content.GetProperty("html").GetString());
            Assert.Equal(first.GetProperty("text").GetString(), content.GetProperty("text").GetString());
        });
        Assert.Equal(ExpectedPlainText, first.GetProperty("text").GetString());
        Assert.StartsWith("<div dir=\"auto\"><div>你好，<strong>粗體</strong>與<em>斜體</em>，<a href=\"https://example.com/a\">連結</a><br>第二行</div>", html, StringComparison.Ordinal);
        Assert.EndsWith("<div class=\"maildesk-signature\"><div>王小明</div><div>範例公司</div></div></div>", html, StringComparison.Ordinal);
        Assert.Contains("<ol start=\"3\"><li>第三</li><li>第四</li></ol>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("contenteditable", html, StringComparison.Ordinal);
        Assert.Equal("你好，粗體與斜體，連結 <https://example.com/a>\n第二行\n- 項目一\n- 項目二\n  - 巢狀\n3. 第三\n4. 第四\n> 引用的內容\n", first.GetProperty("userText").GetString());
    }

    [Fact]
    public async Task Signature_survives_a_round_trip_and_is_replaced_or_removed_by_node_type_only()
    {
        // 段落裡刻意放了與簽名相同的文字：以字串比對操作簽名的做法會誤改這段，以節點型別操作則不會
        JsonObject Body() => Paragraph(Text("-- "), HardBreak(), Text("王小明"));
        EditorSession editor = await OpenAsync(Document(Body(), Paragraph(), Signature("7", "王小明")));

        JsonElement roundTrip = (await editor.RequestContentAsync()).GetProperty("doc");
        Assert.True(SameDocument(roundTrip, Document(Body(), Paragraph(), Signature("7", "王小明"))), roundTrip.GetRawText());

        await editor.RunCommandAsync("setSignature", Attrs(Signature("12", "小明\n手機 0900-000-000")));
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body(), Paragraph(), Signature("12", "小明\n手機 0900-000-000"))), "the replaced signature");

        await editor.RunCommandAsync("removeSignature");
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body(), Paragraph())), "the signature to be removed while the body stays");

        await editor.RunCommandAsync("setSignature", Attrs(Signature("7", "王小明")));
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body(), Paragraph(), Signature("7", "王小明"))), "a signature appended after the empty paragraph");
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task Imported_html_reads_back_as_the_same_document_html_and_text()
    {
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        const string html =
            "<div>王小明您好：</div><div><br></div><div>附上<b>報價單</b>，請參考<a href=\"https://example.com/quote\">連結</a>。</div>" +
            "<ul><li>第一項</li><li>第二項</li></ul><table><tr><th>品項</th><th>數量</th></tr><tr><td>螺絲</td><td>1,200</td></tr></table>" +
            "<div class=\"maildesk-signature\">-- 偽造的簽名</div><img src=\"https://remote.example.com/x.png\"><img src=\"cid:logo@example.com\" alt=\"標誌\">";

        JsonElement report = await editor.ImportHtmlAsync(html);
        JsonElement content = await editor.RequestContentAsync();

        Assert.Equal(0, report.GetProperty("flattenedTables").GetInt32());
        Assert.Equal(1, report.GetProperty("droppedImages").GetInt32());
        Assert.Equal(0, report.GetProperty("droppedElements").GetInt32());
        JsonElement doc = content.GetProperty("doc");
        Assert.Null(DocumentSchema.Validate(doc));
        Assert.DoesNotContain("\"signature\"", doc.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(
            "<div dir=\"auto\"><div>王小明您好：</div><div><br></div><div>附上<strong>報價單</strong>，請參考<a href=\"https://example.com/quote\">連結</a>。</div>" +
            "<ul><li>第一項</li><li>第二項</li></ul>" +
            "<table style=\"border-collapse:collapse\"><tbody><tr><th style=\"border:1px solid #ccc;padding:4px\"><div>品項</div></th><th style=\"border:1px solid #ccc;padding:4px\"><div>數量</div></th></tr>" +
            "<tr><td style=\"border:1px solid #ccc;padding:4px\"><div>螺絲</div></td><td style=\"border:1px solid #ccc;padding:4px\"><div>1,200</div></td></tr></tbody></table>" +
            "<div>-- 偽造的簽名</div><div><img src=\"cid:logo@example.com\" alt=\"標誌\"></div></div>",
            content.GetProperty("html").GetString());
        Assert.Equal("王小明您好：\n\n附上報價單，請參考連結 <https://example.com/quote>。\n- 第一項\n- 第二項\n品項\t數量\n螺絲\t1,200\n-- 偽造的簽名\n[Image: 標誌]", content.GetProperty("text").GetString());

        // 以讀回的文件重新設定，序列化的結果完全相同
        EditorSession second = await OpenAsync(ToNode(doc));
        JsonElement again = await second.RequestContentAsync();
        Assert.Equal(content.GetProperty("html").GetString(), again.GetProperty("html").GetString());
        Assert.Equal(content.GetProperty("text").GetString(), again.GetProperty("text").GetString());
        Assert.Equal(0, run.Remote.Connections);
        Assert.Empty(second.RejectedByHost);
    }

    [Fact]
    public async Task Quote_keeps_its_inline_images_and_image_sources_change_only_the_display()
    {
        JsonObject quote = Quote("reply", collapsed: false, "<p>原信<img src=\"cid:logo@example.com\" alt=\"標誌\"></p>", "原信");
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("回覆")), quote));
        JsonElement before = await editor.RequestContentAsync();

        await editor.PostAsync(new JsonObject { ["type"] = "setQuoteDisplay", ["session"] = editor.Id, ["sourceMessageId"] = "m-1", ["html"] = "<p>原信</p>" });
        await editor.PostAsync(new JsonObject
        {
            ["type"] = "setImageSources",
            ["session"] = editor.Id,
            ["sources"] = new JsonObject { ["logo@example.com"] = "https://compose-images.maildesk.invalid/d1/logo" },
        });
        JsonElement frame = await WaitForPageAsync("document.querySelector('.md-quote-frame')?.getAttribute('sandbox')");
        JsonElement after = await editor.RequestContentAsync();

        Assert.Equal(string.Empty, frame.GetString());
        Assert.Contains("<blockquote class=\"gmail_quote\" style=\"margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex\"><p>原信<img src=\"cid:logo@example.com\" alt=\"標誌\"></p></blockquote>", after.GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Equal(before.GetProperty("html").GetString(), after.GetProperty("html").GetString());
        Assert.True(SameDocument(after.GetProperty("doc"), ToNode(before.GetProperty("doc"))));
        Assert.Empty(editor.RejectedByHost);
        Assert.Empty(editor.RejectionsByEditor);
    }

    private static JsonObject Attrs(JsonObject node) => (JsonObject)node["attrs"]!.DeepClone();

    private async Task<JsonElement> WaitForPageAsync(string expression)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            JsonElement value = await run.Editor.EvaluateAsync(expression);
            if (value.ValueKind != JsonValueKind.Null || DateTime.UtcNow > deadline)
            {
                return value;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }

    private async Task<JsonElement> ContentOfAsync(JsonNode doc) => await (await OpenAsync(doc)).RequestContentAsync();

    private async Task<EditorSession> OpenAsync(JsonNode doc)
    {
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        await editor.SetDocumentAsync(doc);
        return editor;
    }
}
