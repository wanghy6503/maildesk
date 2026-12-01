using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 以 DevTools 協定模擬注音輸入法的組字（Input.imeSetComposition 逐步更新組字區，Input.insertText 確定送出）。
/// 每個情境都檢查：最後的文字完全正確、標記與結構保留、回報給主機的文件從未包含尚未確定的注音，
/// 以及 compositionstart 與 compositionend 次數相符。這是模擬，不能取代真實輸入法的人工驗證。
/// </summary>
public sealed class CompositionTests(WebViewTestRun run)
{
    [Fact]
    public async Task Two_consecutive_characters_compose_and_commit_exactly()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph()));

        await editor.ComposeAsync("中文");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "中文", "the committed text");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("中文")))));
        await AssertCleanCompositionAsync(editor, "two-characters", expectedCompositions: 1);
    }

    [Theory]
    [InlineData("start", 0, 1, "中前後")]
    [InlineData("middle", 1, 2, "前中後")]
    [InlineData("end", 2, 3, "前後中")]
    public async Task Composition_at_any_position_of_a_paragraph_inserts_exactly_there(string position, int offset, int expectedCaret, string expected)
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("前後"))));
        await editor.PlaceCaretAsync("前後", offset, expectedCaret);

        await editor.ComposeAsync("中");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == expected, $"'{expected}'");
        Assert.True(SameDocument(doc, Document(Paragraph(Text(expected)))));
        await AssertCleanCompositionAsync(editor, "position-" + position, expectedCompositions: 1);
    }

    [Fact]
    public async Task Composition_inside_bold_text_keeps_the_bold_mark()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("粗體", Bold()))));
        await editor.PlaceCaretAsync("粗體", 1, 2);

        await editor.ComposeAsync("中");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "粗中體", "the composed text inside bold");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("粗中體", Bold())))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "inside-bold", expectedCompositions: 1);
    }

    [Fact]
    public async Task Composition_inside_a_list_item_keeps_the_list_structure()
    {
        EditorSession editor = await OpenAsync(Document(BulletList(ListItem(Paragraph(Text("項目"))), ListItem(Paragraph(Text("第二項"))))));
        await editor.PlaceCaretAsync("項目", 2, 5);

        await editor.ComposeAsync("一");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "項目一\n第二項", "the composed text in the list item");
        Assert.True(SameDocument(doc, Document(BulletList(ListItem(Paragraph(Text("項目一"))), ListItem(Paragraph(Text("第二項")))))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "inside-list-item", expectedCompositions: 1);
    }

    [Fact]
    public async Task Composition_inside_a_blockquote_keeps_the_quote()
    {
        EditorSession editor = await OpenAsync(Document(Blockquote(Paragraph(Text("引文"))), Paragraph(Text("回覆"))));
        await editor.PlaceCaretAsync("引文", 2, 4);

        await editor.ComposeAsync("字");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "引文字\n回覆", "the composed text in the quote");
        Assert.True(SameDocument(doc, Document(Blockquote(Paragraph(Text("引文字"))), Paragraph(Text("回覆")))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "inside-blockquote", expectedCompositions: 1);
    }

    [Fact]
    public async Task Cancelled_composition_leaves_the_document_unchanged()
    {
        JsonObject original = Document(Paragraph(Text("原文")));
        EditorSession editor = await OpenAsync(original.DeepClone());
        await editor.PlaceCaretAsync("原文", 2, 3);

        await editor.SetCompositionAsync("ㄓ");
        await editor.SetCompositionAsync("ㄓㄨ");
        await editor.CancelCompositionAsync();
        await Task.Delay(300, TestContext.Current.CancellationToken);

        JsonElement content = await editor.RequestContentAsync();
        Assert.True(SameDocument(content.GetProperty("doc"), original), content.GetProperty("doc").GetRawText());
        Assert.All(editor.DocumentChanges, doc => Assert.True(SameDocument(doc, original), "A change was reported for a cancelled composition: " + doc.GetRawText()));
        await AssertCleanCompositionAsync(editor, "cancelled", expectedCompositions: 1);
    }

    [Fact]
    public async Task Composition_right_after_a_formatting_command_uses_the_new_format()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("一般"))));
        await editor.PlaceCaretAsync("一般", 2, 3);

        await editor.RunCommandAsync("toggleBold");
        await editor.WaitForAsync(m => BridgeInbox.IsType(m, "selectionChanged") && m.GetProperty("marks").EnumerateArray().Any(mark => mark.GetString() == "bold"), "bold to become active");
        await editor.ComposeAsync("粗");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "一般粗", "the bold composed text");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("一般"), Text("粗", Bold())))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "after-format-command", expectedCompositions: 1);
    }

    [Fact]
    public async Task Composition_followed_at_once_by_enter_splits_the_paragraph_without_losing_text()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph()));

        await editor.ComposeAsync("中");
        await editor.PressEnterAsync();
        await editor.ComposeAsync("文");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "中\n文", "two paragraphs");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("中")), Paragraph(Text("文")))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "followed-by-enter", expectedCompositions: 2);
    }

    [Fact]
    public async Task Fast_alternation_of_composition_and_plain_typing_keeps_every_character_in_order()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph()));

        await editor.ComposeAsync("中");
        await editor.TypeAsync("a");
        await editor.ComposeAsync("文");
        await editor.TypeAsync("b");
        await editor.ComposeAsync("字");
        await editor.TypeAsync("c");

        JsonElement doc = await editor.WaitForDocumentAsync(d => PlainText(d) == "中a文b字c", "the alternating input");
        Assert.True(SameDocument(doc, Document(Paragraph(Text("中a文b字c")))), doc.GetRawText());
        await AssertCleanCompositionAsync(editor, "fast-alternation", expectedCompositions: 3);
    }

    [Fact]
    public async Task Undo_and_redo_after_composition_restore_the_exact_documents()
    {
        JsonObject before = Document(Paragraph(Text("前後")));
        EditorSession editor = await OpenAsync(before.DeepClone());
        await editor.PlaceCaretAsync("前後", 1, 2);
        await editor.ComposeAsync("你好");
        JsonElement after = await editor.WaitForDocumentAsync(d => PlainText(d) == "前你好後", "the composed text");

        await editor.RunCommandAsync("undo");
        await editor.WaitForDocumentAsync(d => SameDocument(d, before), "undo to restore the document before the composition");
        await editor.RunCommandAsync("redo");
        await editor.WaitForDocumentAsync(d => SameDocument(d, ToNode(after)), "redo to restore the composed document");
        await AssertCleanCompositionAsync(editor, "undo-redo", expectedCompositions: 1);
    }

    private async Task<EditorSession> OpenAsync(JsonNode doc)
    {
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        await editor.SetDocumentAsync(doc);
        return editor;
    }

    /// <summary>每個組字情境共同的檢查，並把觀察到的事件順序寫入證據檔。</summary>
    private async Task AssertCleanCompositionAsync(EditorSession editor, string scenario, int expectedCompositions)
    {
        await Task.Delay(100, TestContext.Current.CancellationToken);
        (int start, int end, string events) = await editor.CompositionEventsAsync();
        IReadOnlyList<JsonElement> changes = editor.DocumentChanges;
        EvidenceFile.Append(
            "editor-composition.jsonl",
            new { scenario, compositionStart = start, compositionEnd = end, documentChanges = changes.Count, events, finalText = changes.Count > 0 ? PlainText(changes[^1]) : null });

        Assert.Equal(expectedCompositions, start);
        Assert.Equal(start, end);
        Assert.All(changes, doc => Assert.False(ContainsBopomofo(PlainText(doc)), "Uncommitted composition text was reported as content: " + doc.GetRawText()));
        Assert.Empty(editor.RejectedByHost);
        Assert.DoesNotContain(editor.Accepted, message => BridgeInbox.IsType(message, "rejected"));
        Assert.DoesNotContain(run.Editor.Log.Snapshot(), e => e.Kind == SecurityEventKind.Request && !e.Uri.StartsWith(run.Editor.Origin + "/", StringComparison.Ordinal));
    }
}
