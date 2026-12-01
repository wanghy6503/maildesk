using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>以程式碼組出編輯器的文件模型（JSON），並從文件取出純文字供斷言使用。</summary>
public static class Doc
{
    public static JsonObject Document(params JsonNode[] blocks) => new() { ["type"] = "doc", ["content"] = new JsonArray(blocks) };

    public static JsonObject Paragraph(params JsonNode[] inline) =>
        inline.Length == 0 ? new JsonObject { ["type"] = "paragraph" } : new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(inline) };

    public static JsonObject Text(string text, params JsonNode[] marks) =>
        marks.Length == 0
            ? new JsonObject { ["type"] = "text", ["text"] = text }
            : new JsonObject { ["type"] = "text", ["text"] = text, ["marks"] = new JsonArray(marks) };

    public static JsonObject Bold() => new() { ["type"] = "bold" };

    public static JsonObject Italic() => new() { ["type"] = "italic" };

    public static JsonObject Link(string href) => new() { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = href } };

    public static JsonObject HardBreak() => new() { ["type"] = "hardBreak" };

    public static JsonObject BulletList(params JsonNode[] items) => new() { ["type"] = "bulletList", ["content"] = new JsonArray(items) };

    public static JsonObject OrderedList(int start, params JsonNode[] items) =>
        new() { ["type"] = "orderedList", ["attrs"] = new JsonObject { ["start"] = start, ["type"] = null }, ["content"] = new JsonArray(items) };

    public static JsonObject ListItem(params JsonNode[] blocks) => new() { ["type"] = "listItem", ["content"] = new JsonArray(blocks) };

    public static JsonObject Blockquote(params JsonNode[] blocks) => new() { ["type"] = "blockquote", ["content"] = new JsonArray(blocks) };

    public static JsonObject Signature(string id, string text) =>
        new() { ["type"] = "signature", ["attrs"] = new JsonObject { ["id"] = id, ["text"] = text } };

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
        if (type == "paragraph")
        {
            var builder = new StringBuilder();
            if (node.TryGetProperty("content", out JsonElement inline))
            {
                foreach (JsonElement child in inline.EnumerateArray())
                {
                    builder.Append(child.GetProperty("type").GetString() == "hardBreak" ? "\n" : child.GetProperty("text").GetString());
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
