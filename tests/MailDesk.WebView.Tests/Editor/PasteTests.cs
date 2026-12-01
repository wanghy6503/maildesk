using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.WebView.Tests.Harness;
using static MailDesk.WebView.Tests.Editor.Doc;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 以合成的 paste 事件送入代表性的剪貼簿內容（text/html 與 text/plain）。
/// 結果必須符合 schema、不含任何指令碼、樣式、事件處理或未知節點，貼上不能觸發任何請求；
/// 表格與圖片目前不在 schema 中，被攤平或丟棄時編輯器必須如實回報，不能默默改變內容。
/// </summary>
public sealed partial class PasteTests(WebViewTestRun run)
{
    private const string PlainTextSample = "第一行\r\n第二行\r\n\r\n第四行 https://example.com/path";

    public static TheoryData<string> Samples => ["word-document", "excel-range", "rich-web-page", "gmail-fragment", "plain-text", "image-data-url"];

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Pasted_content_conforms_to_the_schema_and_carries_nothing_active(string sample)
    {
        (string? html, string? text, string[] phrases, int tables, int images) = Clipboard(sample);
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        await editor.SetDocumentAsync(Document(Paragraph()));

        await editor.PasteAsync(html, text);

        if (tables > 0 || images > 0)
        {
            JsonElement report = await editor.WaitForAsync(m => BridgeInbox.IsType(m, "pasteReport"), "the paste report");
            Assert.Equal(tables, report.GetProperty("flattenedTables").GetInt32());
            Assert.Equal(images, report.GetProperty("droppedImages").GetInt32());
        }

        if (phrases.Length > 0)
        {
            await editor.WaitForDocumentAsync(d => phrases.All(phrase => PlainText(d).Contains(phrase, StringComparison.Ordinal)), "the pasted text");
        }

        await Task.Delay(200, TestContext.Current.CancellationToken);
        JsonElement content = await editor.RequestContentAsync();
        JsonElement doc = content.GetProperty("doc");
        string serialized = content.GetProperty("html").GetString()!;
        Publish(sample, doc, serialized, editor);

        Assert.Null(DocumentSchema.Validate(doc));
        Assert.DoesNotMatch(ForbiddenElements(), serialized);
        Assert.DoesNotMatch(EventHandlerAttribute(), serialized);
        Assert.DoesNotMatch(PresentationAttribute(), serialized);
        Assert.DoesNotContain("javascript:", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("MailDesk 撰寫", await run.Editor.DocumentTitleAsync());
        Assert.DoesNotContain(run.Editor.Log.Snapshot(), e => e.Kind == SecurityEventKind.Request && !e.Uri.StartsWith(run.Editor.Origin + "/", StringComparison.Ordinal));
        Assert.Equal(0, run.Remote.Connections);
        Assert.Empty(editor.RejectedByHost);
        if (images == 0 || phrases.Length > 0)
        {
            Assert.All(phrases, phrase => Assert.Contains(phrase, PlainText(doc), StringComparison.Ordinal));
        }

        if (editor.DocumentChanges.Count > 0)
        {
            // 貼上是一個可復原的步驟：復原後回到貼上前的空白文件
            await editor.RunCommandAsync("undo");
            await editor.WaitForDocumentAsync(d => SameDocument(d, Document(Paragraph())), "undo to restore the document before the paste");
        }
        else
        {
            Assert.True(SameDocument(doc, Document(Paragraph())), "A paste that changed nothing reported no change, but the document differs.");
        }
    }

    [Fact]
    public async Task Formatting_and_safe_links_survive_a_word_paste_while_unsafe_links_lose_their_target()
    {
        run.Editor.ResetEvidence(run.Remote);
        EditorSession editor = await EditorSession.OpenAsync(run.Editor);
        await editor.SetDocumentAsync(Document(Paragraph()));
        (string? word, _, _, _, _) = Clipboard("word-document");
        (string? web, _, _, _, _) = Clipboard("rich-web-page");

        await editor.PasteAsync(word, "會議紀錄");
        await editor.WaitForDocumentAsync(d => PlainText(d).Contains("規格文件", StringComparison.Ordinal), "the word paste");
        await editor.PasteAsync(web, "產品公告");
        await editor.WaitForDocumentAsync(d => PlainText(d).Contains("版本說明", StringComparison.Ordinal), "the web paste");
        JsonElement doc = (await editor.RequestContentAsync()).GetProperty("doc");

        Assert.Contains("bold", MarksOf(doc, "會議紀錄"));
        Assert.Contains("italic", MarksOf(doc, "完成驗證"));
        Assert.Contains("link:https://example.com/spec", MarksOf(doc, "規格文件"));
        Assert.Contains("bold", MarksOf(doc, "今天"));
        Assert.Contains("link:https://example.com/notes", MarksOf(doc, "版本說明"));
        Assert.DoesNotContain(MarksOf(doc, "危險連結"), mark => mark.StartsWith("link", StringComparison.Ordinal));
        Assert.DoesNotContain(MarksOf(doc, "資料連結"), mark => mark.StartsWith("link", StringComparison.Ordinal));
    }

    private static (string? Html, string? Text, string[] Phrases, int Tables, int Images) Clipboard(string sample) => sample switch
    {
        "word-document" => (Resource(sample), "會議紀錄\r\n本週進度：完成驗證。\r\n第一項待辦\r\n規格文件", ["會議紀錄", "本週進度：完成驗證。", "第一項待辦", "規格文件"], 0, 0),
        "excel-range" => (Resource(sample), "品項\t數量\r\n螺絲\t1,200\r\n墊片\t350\r\n", ["品項", "數量", "螺絲", "1,200", "墊片", "350"], 1, 0),
        "rich-web-page" => (Resource(sample), "產品公告 新版本今天上線", ["產品公告", "新版本今天上線，請參考版本說明。", "危險連結", "資料連結", "功能一", "功能二"], 0, 2),
        "gmail-fragment" => (Resource(sample), "王小明您好：", ["王小明您好：", "附上報價單，請參考。", "第一階段", "第二階段", "請提供報價。", "陳志明"], 0, 0),
        "plain-text" => (null, PlainTextSample, ["第一行", "第二行", "第四行"], 0, 0),
        "image-data-url" => (Resource(sample), null, [], 0, 1),
        _ => throw new ArgumentException($"Unknown clipboard sample '{sample}'.", nameof(sample)),
    };

    private static string Resource(string name)
    {
        using Stream stream = typeof(PasteTests).Assembly.GetManifestResourceStream($"Editor.Clipboard.{name}.html")
            ?? throw new ArgumentException($"Missing clipboard sample '{name}'.", nameof(name));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>含有指定文字的文字節點帶有的標記（連結以「link:網址」表示）。</summary>
    private static IReadOnlyList<string> MarksOf(JsonElement doc, string text) =>
        FindMarks(doc, text) ?? throw new InvalidOperationException($"Text '{text}' is not in the document: {doc.GetRawText()}");

    private static IReadOnlyList<string>? FindMarks(JsonElement node, string text)
    {
        if (node.TryGetProperty("text", out JsonElement value))
        {
            if (!value.GetString()!.Contains(text, StringComparison.Ordinal))
            {
                return null;
            }

            return node.TryGetProperty("marks", out JsonElement marks)
                ? [.. marks.EnumerateArray().Select(mark => mark.GetProperty("type").GetString() == "link"
                    ? "link:" + mark.GetProperty("attrs").GetProperty("href").GetString()
                    : mark.GetProperty("type").GetString()!)]
                : [];
        }

        if (node.TryGetProperty("content", out JsonElement content))
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                IReadOnlyList<string>? found = FindMarks(child, text);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static void Publish(string sample, JsonElement doc, string html, EditorSession editor)
    {
        JsonElement? report = editor.Accepted.Where(m => BridgeInbox.IsType(m, "pasteReport")).Select(m => (JsonElement?)m).LastOrDefault();
        EvidenceFile.Append("editor-paste.jsonl", new
        {
            sample,
            text = PlainText(doc),
            blocks = doc.GetProperty("content").EnumerateArray().Select(block => block.GetProperty("type").GetString()).ToArray(),
            html,
            pasteReport = report?.GetRawText(),
        });
    }

    [GeneratedRegex(@"<\s*(script|style|img|picture|table|iframe|object|embed|svg|form|input|button|meta|link|o:p|xml|video|audio)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenElements();

    [GeneratedRegex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex EventHandlerAttribute();

    [GeneratedRegex(@"\s(style|class|id|target|background|src|srcset)\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex PresentationAttribute();
}
