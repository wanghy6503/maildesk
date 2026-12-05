using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>以程式碼組出編輯器的文件模型（JSON），並從文件取出純文字供斷言使用。</summary>
public static class Doc
{
    public static JsonObject Document(params JsonNode[] blocks) => new() { ["type"] = "doc", ["content"] = new JsonArray(blocks) };

    /// <summary>段落；編輯器回報的段落一定帶對齊與縮排（預設值為靠左、0 層）。</summary>
    public static JsonObject Paragraph(params JsonNode[] inline)
    {
        var paragraph = new JsonObject { ["type"] = "paragraph", ["attrs"] = new JsonObject { ["align"] = "left", ["indent"] = 0 } };
        if (inline.Length > 0)
        {
            paragraph["content"] = new JsonArray(inline);
        }

        return paragraph;
    }

    public static JsonObject Text(string text, params JsonNode[] marks) =>
        marks.Length == 0
            ? new JsonObject { ["type"] = "text", ["text"] = text }
            : new JsonObject { ["type"] = "text", ["text"] = text, ["marks"] = new JsonArray(marks) };

    public static JsonObject Bold() => new() { ["type"] = "bold" };

    public static JsonObject Italic() => new() { ["type"] = "italic" };

    public static JsonObject Underline() => new() { ["type"] = "underline" };

    public static JsonObject Color(string color) => new() { ["type"] = "textColor", ["attrs"] = new JsonObject { ["color"] = color } };

    public static JsonObject Link(string href) => new() { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = href } };

    public static JsonObject HardBreak() => new() { ["type"] = "hardBreak" };

    public static JsonObject BulletList(params JsonNode[] items) => new() { ["type"] = "bulletList", ["content"] = new JsonArray(items) };

    public static JsonObject OrderedList(int start, params JsonNode[] items) =>
        new() { ["type"] = "orderedList", ["attrs"] = new JsonObject { ["start"] = start }, ["content"] = new JsonArray(items) };

    public static JsonObject ListItem(params JsonNode[] blocks) => new() { ["type"] = "listItem", ["content"] = new JsonArray(blocks) };

    public static JsonObject Blockquote(params JsonNode[] blocks) => new() { ["type"] = "blockquote", ["content"] = new JsonArray(blocks) };

    /// <summary>簽名：識別碼是十進位數字（空字串表示臨時簽名），HTML 為每行一個 div。</summary>
    public static JsonObject Signature(string id, string text) =>
        new()
        {
            ["type"] = "signature",
            ["attrs"] = new JsonObject
            {
                ["id"] = id,
                ["html"] = string.Concat(text.Split('\n').Select(line => $"<div>{System.Net.WebUtility.HtmlEncode(line)}</div>")),
                ["text"] = text,
            },
        };

    public static JsonObject Quote(string kind, bool collapsed, string html, string text) =>
        new()
        {
            ["type"] = "quote",
            ["attrs"] = new JsonObject
            {
                ["sourceMessageId"] = "m-1",
                ["kind"] = kind,
                ["attribution"] = kind == "reply" ? "林大華 寫道：" : string.Empty,
                ["html"] = html,
                ["text"] = text,
                ["collapsed"] = collapsed,
            },
        };

    public static JsonNode ToNode(JsonElement element) => JsonNode.Parse(element.GetRawText())!;

    public static bool SameDocument(JsonElement actual, JsonNode expected) => JsonNode.DeepEquals(ToNode(actual), expected);

    /// <summary>文件中所有文字，段落之間以換行分隔；簽名以屬性中的文字表示。</summary>
    public static string PlainText(JsonElement doc)
    {
        var lines = new List<string>();
        Collect(doc, lines);
        return string.Join('\n', lines);
    }

    /// <summary>注音符號與聲調符號；出現在已回報的文件中代表尚未確定的組字文字被當成內容送出。</summary>
    public static bool ContainsBopomofo(string text) =>
        text.Any(character => character is >= '㄀' and <= 'ㄯ' or >= 'ㆠ' and <= 'ㆿ' or 'ˊ' or 'ˇ' or 'ˋ' or '˙');

    private static void Collect(JsonElement node, List<string> lines)
    {
        string type = node.GetProperty("type").GetString()!;
        if (type is "paragraph" or "codeBlock")
        {
            var builder = new StringBuilder();
            if (node.TryGetProperty("content", out JsonElement inline))
            {
                foreach (JsonElement child in inline.EnumerateArray())
                {
                    builder.Append(child.GetProperty("type").GetString() switch
                    {
                        "hardBreak" => "\n",
                        "templateVariable" => child.GetProperty("attrs").GetProperty("name").GetString(),
                        _ => child.GetProperty("text").GetString(),
                    });
                }
            }

            lines.Add(builder.ToString());
            return;
        }

        if (type == "signature")
        {
            lines.Add(node.GetProperty("attrs").GetProperty("text").GetString()!);
            return;
        }

        if (node.TryGetProperty("content", out JsonElement content))
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                Collect(child, lines);
            }
        }
    }
}
