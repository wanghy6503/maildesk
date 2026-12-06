using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 撰寫助手在真實 WebView2 中的協定：讀出選取的範圍與文字、只在範圍內的文字沒有改動時取代、取代可以復原，
/// 以及輸入法組字期間只回報狀態（不含文字）而且拒絕讀取與取代。輸入一律經由 DevTools 協定，不使用作業系統的鍵盤。
/// </summary>
public sealed class AssistantRangeTests(WebViewTestRun run)
{
    [Fact]
    public async Task A_suggestion_replaces_the_range_after_typing_elsewhere_and_undo_restores_the_original()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("開頭")), Paragraph(Text("請改寫這一句")), Signature("7", "王小明")));
        await editor.SelectTextAsync("請改寫這一句");
        JsonElement range = await editor.TryRequestSelectionAsync() ?? throw new InvalidOperationException("The selection was not read.");
        Assert.Equal("請改寫這一句", range.GetProperty("text").GetString());
        Assert.False(range.GetProperty("whole").GetBoolean());

        await editor.PlaceCaretAsync("開頭", 2);
        await editor.TypeAsync("x");
        await editor.WaitForDocumentAsync(d => PlainText(d).StartsWith("開頭x", StringComparison.Ordinal), "the typing before the range");

        Assert.Null(await editor.ReplaceRangeAsync(range, "已改寫的句子"));
        JsonElement replaced = await editor.WaitForDocumentAsync(d => PlainText(d).Contains("已改寫的句子", StringComparison.Ordinal), "the replacement");
        Assert.True(SameDocument(replaced, Document(Paragraph(Text("開頭x")), Paragraph(Text("已改寫的句子")), Signature("7", "王小明"))), replaced.GetRawText());

        await editor.RunCommandAsync("undo");
        await editor.WaitForDocumentAsync(
            d => SameDocument(d, Document(Paragraph(Text("開頭x")), Paragraph(Text("請改寫這一句")), Signature("7", "王小明"))),
            "undo to restore only the replaced text");
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task A_suggestion_is_not_applied_when_the_text_in_the_range_was_edited_and_the_edit_is_kept()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("原本的句子"))));
        await editor.SelectTextAsync("原本的句子");
        JsonElement range = await editor.TryRequestSelectionAsync() ?? throw new InvalidOperationException("The selection was not read.");

        await editor.PlaceCaretAsync("原本的句子", 2);
        await editor.TypeAsync("z");
        await editor.WaitForDocumentAsync(d => PlainText(d) == "原本z的句子", "the edit inside the range");

        Assert.Equal("invalid-payload", await editor.ReplaceRangeAsync(range, "建議的句子"));
        JsonElement content = (await editor.RequestContentAsync()).GetProperty("doc");
        Assert.True(SameDocument(content, Document(Paragraph(Text("原本z的句子")))), content.GetRawText());
        Assert.Empty(editor.RejectedByHost);
    }

    [Fact]
    public async Task Without_a_selection_the_whole_body_before_the_signature_is_read_and_replaced()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("筆記")), Paragraph(), Signature("7", "王小明")));
        await editor.PlaceCaretAsync("筆記", 1);
        JsonElement range = await editor.TryRequestSelectionAsync() ?? throw new InvalidOperationException("The selection was not read.");
        Assert.True(range.GetProperty("whole").GetBoolean());
        Assert.Equal("筆記\n", range.GetProperty("text").GetString());

        Assert.Null(await editor.ReplaceRangeAsync(range, "您好：\n\n謝謝。\n"));
        JsonElement replaced = await editor.WaitForDocumentAsync(d => PlainText(d).StartsWith("您好：", StringComparison.Ordinal), "the replaced body");
        Assert.True(
            SameDocument(replaced, Document(Paragraph(Text("您好：")), Paragraph(), Paragraph(Text("謝謝。")), Paragraph(), Signature("7", "王小明"))),
            replaced.GetRawText());
    }

    [Fact]
    public async Task Composition_is_reported_without_text_and_reading_or_replacing_waits_until_it_ends()
    {
        EditorSession editor = await OpenAsync(Document(Paragraph(Text("前文")), Paragraph(Text("後文"))));
        await editor.SelectTextAsync("前文");
        JsonElement range = await editor.TryRequestSelectionAsync() ?? throw new InvalidOperationException("The selection was not read.");
        await editor.PlaceCaretAsync("後文", 2);
        long revision = editor.Revision;
        int rejectionsBefore = editor.RejectionsByEditor.Count;

        await editor.ComposeAsync("中", async () =>
        {
            await editor.WaitForAsync(m => BridgeInbox.IsType(m, "composition") && m.GetProperty("composing").GetBoolean(), "the composition to start");
            await editor.PostAsync(new JsonObject { ["type"] = "requestSelection", ["session"] = editor.Id, ["revision"] = revision, ["requestId"] = "during" });
            await editor.PostAsync(new JsonObject
            {
                ["type"] = "runCommand",
                ["session"] = editor.Id,
                ["revision"] = revision,
                ["command"] = "replaceRange",
                ["args"] = new JsonObject { ["range"] = range.GetProperty("requestId").GetString(), ["expected"] = "前文", ["text"] = "建議" },
            });
            await editor.WaitForAsync(_ => editor.RejectionsByEditor.Count >= rejectionsBefore + 2, "the two rejections");
        });

        await editor.WaitForAsync(m => BridgeInbox.IsType(m, "composition") && !m.GetProperty("composing").GetBoolean(), "the composition to end");
        Assert.Equal(["composing", "composing"], editor.RejectionsByEditor.Skip(rejectionsBefore));
        Assert.All(
            editor.Accepted.Where(m => BridgeInbox.IsType(m, "composition")),
            m => Assert.Equal(["composing", "session", "type"], m.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));

        // 組字在範圍之外：結束之後取代照常套用
        Assert.Null(await editor.ReplaceRangeAsync(range, "建議"));
        await editor.WaitForDocumentAsync(d => PlainText(d) == "建議\n後文中", "the replacement after the composition");
        Assert.Empty(editor.RejectedByHost);
    }

    private async Task<EditorSession> OpenAsync(JsonNode doc)
    {
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        await editor.SetDocumentAsync(doc);
        return editor;
    }
}
