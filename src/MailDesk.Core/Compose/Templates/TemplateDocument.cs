using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MailDesk.Core.Compose.Templates;

/// <summary>
/// 範本與草稿文件模型（編輯器的 JSON）的轉換：範本變數的辨識與填值、插入範本時交給編輯器的區塊、
/// 純文字草稿用的段落，以及從草稿建立範本時去掉的具型別節點。只依輸入計算，不讀寫資料庫。
/// </summary>
/// <remarks>無法解析的 JSON 擲出 <see cref="ArgumentException"/>；呼叫端只傳入編輯器產生或保存過的文件。</remarks>
public static partial class TemplateDocument
{
    /// <summary>範本變數名稱的最大長度（與編輯器的限制相同）。</summary>
    public const int MaxVariableNameLength = 100;

    /// <summary>簽名、引文與轉寄標頭：插入範本時保留，範本與從草稿建立的範本中不能有它們。</summary>
    private static readonly string[] TypedBlocks = ["signature", "quote", "forwardHeader"];

    private const string EmptyParagraph = """{"type":"paragraph"}""";

    /// <summary>
    /// 把文字中的 <c>{{名稱}}</c> 轉為範本變數節點（名稱去掉前後空白；空的、太長、含控制字元或大括號的不轉換），
    /// 標記保留在變數節點上。已經是範本變數的節點不變。傳回新的文件 JSON。
    /// </summary>
    public static string ParseVariables(string documentJson)
    {
        JsonObject document = Parse(documentJson);
        ConvertVariables(document);
        return document.ToJsonString();
    }

    /// <summary>
    /// 插入範本時交給編輯器 <c>applyTemplate</c> 的區塊（JSON 陣列）：範本文件的頂層區塊去掉具型別的節點，
    /// 文字中的 <c>{{名稱}}</c> 轉為變數，名稱在 <paramref name="values"/> 中而且值不是 <see langword="null"/> 的變數換成文字（保留標記）。
    /// 其他變數保留為空白變數，等待使用者填寫。
    /// </summary>
    /// <param name="documentJson">範本的文件模型。</param>
    /// <param name="values">變數名稱到值；沒有值的變數不列或值為 <see langword="null"/>。</param>
    public static string HtmlContent(string documentJson, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        JsonObject document = Parse(documentJson);
        ConvertVariables(document);
        Fill(document, values);
        var content = new JsonArray();
        foreach (JsonNode? block in Blocks(document))
        {
            if (block is JsonObject node && !IsTypedBlock(node))
            {
                content.Add(node.DeepClone());
            }
        }

        return content.ToJsonString();
    }

    /// <summary>
    /// 純文字草稿插入範本時交給編輯器的段落（JSON 陣列，純文字格式只有沒有屬性的段落與文字）：
    /// 範本文件的每個文字區塊成為一行，清單項目以 <c>- </c> 或 <c>1. </c> 開頭、引述加 <c>&gt; </c>，圖片省略；
    /// 有值的變數換成值，沒有值的變數以 <c>{{名稱}}</c> 的文字保留。
    /// </summary>
    public static string PlainContent(string documentJson, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        JsonObject document = Parse(documentJson);
        ConvertVariables(document);
        var lines = new List<string>();
        foreach (JsonNode? block in Blocks(document))
        {
            if (block is JsonObject node && !IsTypedBlock(node))
            {
                AppendLines(node, string.Empty, values, lines);
            }
        }

        var content = new JsonArray();
        foreach (string line in lines.Count > 0 ? lines : [string.Empty])
        {
            var paragraph = new JsonObject { ["type"] = "paragraph" };
            if (line.Length > 0)
            {
                paragraph["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = line });
            }

            content.Add(paragraph);
        }

        return content.ToJsonString();
    }

    /// <summary>
    /// 從草稿建立範本的文件：去掉簽名、引文與轉寄標頭，其他內容不變；去掉之後沒有任何區塊時是一個空段落。
    /// </summary>
    public static string FromDraft(string documentJson)
    {
        JsonObject document = Parse(documentJson);
        var kept = new JsonArray();
        foreach (JsonNode? block in Blocks(document))
        {
            if (block is JsonObject node && !IsTypedBlock(node))
            {
                kept.Add(node.DeepClone());
            }
        }

        if (kept.Count == 0)
        {
            kept.Add(JsonNode.Parse(EmptyParagraph));
        }

        return new JsonObject { ["type"] = "doc", ["content"] = kept }.ToJsonString();
    }

    /// <summary>
    /// 草稿中有插入範本會取代的內容：簽名、引文、轉寄標頭以外的區塊中有文字、圖片、變數、分隔線或表格等任何節點
    /// （只有空段落不算）。插入範本前，已修改的草稿有這種內容時要先確認。
    /// </summary>
    public static bool HasReplaceableContent(string? documentJson)
    {
        if (string.IsNullOrWhiteSpace(documentJson))
        {
            return false;
        }

        JsonObject document = Parse(documentJson);
        foreach (JsonNode? block in Blocks(document))
        {
            if (block is not JsonObject node || IsTypedBlock(node))
            {
                continue;
            }

            if (TypeOf(node) != "paragraph" || node["content"] is JsonArray { Count: > 0 } children && children.Any(HasSubstance))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>文件中圖片節點參照的 Content-ID（不重複，依出現的順序）。</summary>
    public static IReadOnlyList<string> ImageContentIds(string documentJson)
    {
        JsonObject document = Parse(documentJson);
        var found = new List<string>();
        Visit(document, node =>
        {
            if (TypeOf(node) == "image" && node["attrs"] is JsonObject attributes && attributes["cid"] is JsonValue value
                && value.TryGetValue(out string? contentId) && !string.IsNullOrEmpty(contentId) && !found.Contains(contentId, StringComparer.Ordinal))
            {
                found.Add(contentId);
            }
        });
        return found;
    }

    /// <summary>文件中的範本變數名稱（不重複，依出現的順序；文字中的 <c>{{名稱}}</c> 也算）。</summary>
    public static IReadOnlyList<string> VariableNames(string documentJson)
    {
        JsonObject document = Parse(documentJson);
        ConvertVariables(document);
        var names = new List<string>();
        Visit(document, node =>
        {
            if (VariableName(node) is { } name && !names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }
        });
        return names;
    }

    private static bool HasSubstance(JsonNode? inline) =>
        inline is JsonObject node && (TypeOf(node) != "text" || node["text"] is JsonValue text && text.TryGetValue(out string? value) && value.Length > 0);

    private static JsonObject Parse(string documentJson)
    {
        ArgumentNullException.ThrowIfNull(documentJson);
        try
        {
            return JsonNode.Parse(documentJson) as JsonObject ?? throw new ArgumentException("The document is not a JSON object.", nameof(documentJson));
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The document is not valid JSON.", nameof(documentJson), exception);
        }
    }

    private static IEnumerable<JsonNode?> Blocks(JsonObject document) => document["content"] as JsonArray ?? [];

    private static string? TypeOf(JsonObject node) => node["type"] is JsonValue value && value.TryGetValue(out string? type) ? type : null;

    private static bool IsTypedBlock(JsonObject node) => TypedBlocks.Contains(TypeOf(node), StringComparer.Ordinal);

    private static string? VariableName(JsonObject node) =>
        TypeOf(node) == "templateVariable" && node["attrs"] is JsonObject attributes && attributes["name"] is JsonValue value
            && value.TryGetValue(out string? name) ? name : null;

    private static void Visit(JsonObject node, Action<JsonObject> visit)
    {
        visit(node);
        if (node["content"] is JsonArray children)
        {
            foreach (JsonNode? child in children)
            {
                if (child is JsonObject element)
                {
                    Visit(element, visit);
                }
            }
        }
    }

    /// <summary>每個節點的子節點中，文字裡的 <c>{{名稱}}</c> 拆成文字與變數節點。</summary>
    private static void ConvertVariables(JsonObject node)
    {
        if (node["content"] is not JsonArray children)
        {
            return;
        }

        var replaced = new JsonArray();
        bool changed = false;
        foreach (JsonNode? child in children)
        {
            if (child is not JsonObject element)
            {
                continue;
            }

            if (TypeOf(element) == "text" && element["text"] is JsonValue value && value.TryGetValue(out string? text) && VariablePattern().IsMatch(text))
            {
                changed = true;
                foreach (JsonObject piece in SplitText(text, element["marks"]))
                {
                    replaced.Add(piece);
                }

                continue;
            }

            ConvertVariables(element);
            replaced.Add(element.DeepClone());
        }

        if (changed)
        {
            node["content"] = replaced;
        }
    }

    private static IEnumerable<JsonObject> SplitText(string text, JsonNode? marks)
    {
        int position = 0;
        foreach (Match match in VariablePattern().Matches(text))
        {
            string name = match.Groups[1].Value.Trim();
            if (!IsVariableName(name))
            {
                continue;
            }

            if (match.Index > position)
            {
                yield return Text(text[position..match.Index], marks);
            }

            var variable = new JsonObject { ["type"] = "templateVariable", ["attrs"] = new JsonObject { ["name"] = name } };
            if (marks is not null)
            {
                variable["marks"] = marks.DeepClone();
            }

            yield return variable;
            position = match.Index + match.Length;
        }

        if (position < text.Length)
        {
            yield return Text(text[position..], marks);
        }
    }

    private static bool IsVariableName(string name) =>
        name.Length is > 0 and <= MaxVariableNameLength && !name.Any(c => char.IsControl(c) || c is '{' or '}');

    private static JsonObject Text(string text, JsonNode? marks)
    {
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (marks is not null)
        {
            node["marks"] = marks.DeepClone();
        }

        return node;
    }

    /// <summary>有值的變數換成文字節點（標記沿用變數的）；值是空字串的也換掉（等於刪除變數）。</summary>
    private static void Fill(JsonObject node, IReadOnlyDictionary<string, string?> values)
    {
        if (node["content"] is not JsonArray children)
        {
            return;
        }

        var filled = new JsonArray();
        foreach (JsonNode? child in children)
        {
            if (child is not JsonObject element)
            {
                continue;
            }

            if (VariableName(element) is { } name && values.TryGetValue(name, out string? value) && value is not null)
            {
                if (value.Length > 0)
                {
                    filled.Add(Text(value, element["marks"]));
                }

                continue;
            }

            Fill(element, values);
            filled.Add(element.DeepClone());
        }

        node["content"] = filled;
    }

    /// <summary>一個區塊轉為純文字的行；巢狀的清單與引述依它們的前綴縮排。</summary>
    private static void AppendLines(JsonObject block, string prefix, IReadOnlyDictionary<string, string?> values, List<string> lines)
    {
        switch (TypeOf(block))
        {
            case "paragraph":
            case "codeBlock":
                foreach (string line in InlineText(block, values).Split('\n'))
                {
                    lines.Add(prefix + line);
                }

                break;
            case "horizontalRule":
                lines.Add(prefix + "---");
                break;
            case "image":
                break;
            case "blockquote":
                foreach (JsonObject child in Children(block))
                {
                    AppendLines(child, prefix + "> ", values, lines);
                }

                break;
            case "bulletList":
            case "orderedList":
                bool ordered = TypeOf(block) == "orderedList";
                int number = ordered && block["attrs"] is JsonObject listAttributes && listAttributes["start"] is JsonValue start && start.TryGetValue(out int first) ? first : 1;
                foreach (JsonObject item in Children(block))
                {
                    string marker = ordered ? $"{number++}. " : "- ";
                    int before = lines.Count;
                    foreach (JsonObject child in Children(item))
                    {
                        AppendLines(child, prefix, values, lines);
                    }

                    if (lines.Count == before)
                    {
                        lines.Add(prefix);
                    }

                    lines[before] = prefix + marker + lines[before][prefix.Length..];
                    for (int i = before + 1; i < lines.Count; i++)
                    {
                        lines[i] = prefix + new string(' ', marker.Length) + lines[i][prefix.Length..];
                    }
                }

                break;
            default:
                // 表格與其他容器：子區塊依序成為行
                foreach (JsonObject child in Children(block))
                {
                    AppendLines(child, prefix, values, lines);
                }

                break;
        }
    }

    private static IEnumerable<JsonObject> Children(JsonObject node) => (node["content"] as JsonArray ?? []).OfType<JsonObject>();

    private static string InlineText(JsonObject block, IReadOnlyDictionary<string, string?> values)
    {
        var text = new StringBuilder();
        foreach (JsonObject inline in Children(block))
        {
            switch (TypeOf(inline))
            {
                case "text" when inline["text"] is JsonValue value && value.TryGetValue(out string? part):
                    text.Append(part);
                    break;
                case "hardBreak":
                    text.Append('\n');
                    break;
                case "templateVariable" when VariableName(inline) is { } name:
                    text.Append(values.TryGetValue(name, out string? filled) && filled is not null ? filled : "{{" + name + "}}");
                    break;
            }
        }

        return text.ToString();
    }

    [GeneratedRegex(@"\{\{([^{}\r\n]{1,200})\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex VariablePattern();
}
