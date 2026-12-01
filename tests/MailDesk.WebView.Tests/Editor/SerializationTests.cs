using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>文件模型到 HTML 與純文字的序列化，以及具型別的簽名節點。</summary>
public sealed class SerializationTests(WebViewTestRun run)
{
    private const string ExpectedPlainText =
        "你好，粗體與斜體，連結 <https://example.com/a>\n第二行\n\n" +
        "- 項目一\n- 項目二\n  - 巢狀\n\n" +
        "3. 第三\n4. 第四\n\n" +
        "> 引用的內容\n\n" +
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
        Assert.Contains("<div class=\"signature\" data-signature-id=\"work\"><div>王小明</div><div>範例公司</div></div>", html, StringComparison.Ordinal);
        Assert.Contains("<a rel=\"noopener noreferrer nofollow\" href=\"https://example.com/a\">連結</a>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("contenteditable", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signature_survives_a_round_trip_and_is_replaced_or_removed_by_node_type_only()
    {
        // 段落裡刻意放了與簽名相同的文字：以字串比對操作簽名的做法會誤改這段，以節點型別操作則不會
        JsonObject Body() => Paragraph(Text("-- "), HardBreak(), Text("王小明"));
        EditorSession editor = await OpenAsync(Document(Body(), Signature("work", "王小明")));

        JsonElement roundTrip = (await editor.RequestContentAsync()).GetProperty("doc");
        Assert.True(SameDocument(roundTrip, Document(Body(), Signature("work", "王小明"))), roundTrip.GetRawText());

        await editor.RunCommandAsync("setSignature", new JsonObject { ["id"] = "personal", ["text"] = "小明\n手機 0900-000-000" });
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body(), Signature("personal", "小明\n手機 0900-000-000"))), "the replaced signature");

        await editor.RunCommandAsync("removeSignature");
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body())), "the signature to be removed while the body stays");

        await editor.RunCommandAsync("setSignature", new JsonObject { ["id"] = "work", ["text"] = "王小明" });
        await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Body(), Signature("work", "王小明"))), "a signature appended at the end");
        Assert.Empty(editor.RejectedByHost);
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
