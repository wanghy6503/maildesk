using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 主機端的編輯器協定：檢查編輯器送來的每一則訊息。文件變更的修訂必須嚴格遞增；
/// 其他訊息的修訂不得比主機已接受的最後修訂舊。文件內容必須完全符合編輯器的 schema。
/// </summary>
public static partial class EditorProtocol
{
    public static readonly IReadOnlySet<string> EditorMessageTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ready", "documentChanged", "selectionChanged", "content", "pasteReport", "rejected",
    };

    /// <summary>檢查一則編輯器訊息；接受時傳回 null，否則傳回拒絕原因。</summary>
    public static string? Validate(JsonElement message, string session, long lastRevision)
    {
        if (!BridgeEnvelope.TryRead(message, session, EditorMessageTypes, out string type, out long revision, out string? rejection))
        {
            return rejection;
        }

        if (type == "documentChanged" ? revision <= lastRevision : revision < lastRevision)
        {
            return "stale-revision";
        }

        bool valid = type switch
        {
            "ready" => BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision"),
            "documentChanged" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "doc")
                && DocumentSchema.Validate(message.GetProperty("doc")) is null,
            "selectionChanged" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "focused", "from", "to", "marks", "blocks")
                && message.GetProperty("focused").ValueKind is JsonValueKind.True or JsonValueKind.False
                && BridgeEnvelope.IsNonNegativeInteger(message, "from")
                && BridgeEnvelope.IsNonNegativeInteger(message, "to")
                && IsNameList(message, "marks", DocumentSchema.MarkTypes)
                && IsNameList(message, "blocks", DocumentSchema.NodeTypes),
            "content" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "requestId", "doc", "html", "text")
                && BridgeEnvelope.IsString(message, "requestId", out string requestId)
                && RequestIdPattern().IsMatch(requestId)
                && DocumentSchema.Validate(message.GetProperty("doc")) is null
                && BridgeEnvelope.IsString(message, "html", out _)
                && BridgeEnvelope.IsString(message, "text", out _),
            "pasteReport" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "flattenedTables", "droppedImages")
                && BridgeEnvelope.IsNonNegativeInteger(message, "flattenedTables")
                && BridgeEnvelope.IsNonNegativeInteger(message, "droppedImages"),
            "rejected" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "reason", "rejectedType")
                && BridgeEnvelope.IsString(message, "reason", out _)
                && message.GetProperty("rejectedType").ValueKind is JsonValueKind.String or JsonValueKind.Null,
            _ => false,
        };
        return valid ? null : "invalid-payload";
    }

    private static bool IsNameList(JsonElement message, string name, IReadOnlySet<string> allowed) =>
        message.TryGetProperty(name, out JsonElement list)
        && list.ValueKind == JsonValueKind.Array
        && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && allowed.Contains(item.GetString()!));

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex RequestIdPattern();
}

/// <summary>
/// 編輯器文件模型的允許清單（與頁面端的 schema 一致）：未知的節點、標記或屬性，
/// 以及不安全的連結網址，都代表文件不符合 schema。
/// </summary>
public static class DocumentSchema
{
    public static readonly IReadOnlySet<string> MarkTypes = new HashSet<string>(StringComparer.Ordinal) { "bold", "italic", "link" };

    private static readonly Dictionary<string, string[]> NodeAttributes = new(StringComparer.Ordinal)
    {
        ["doc"] = [],
        ["paragraph"] = [],
        ["text"] = [],
        ["hardBreak"] = [],
        ["bulletList"] = [],
        ["orderedList"] = ["start", "type"],
        ["listItem"] = [],
        ["blockquote"] = [],
        ["signature"] = ["id", "text"],
    };

    private static readonly string[] BlockTypes = ["paragraph", "bulletList", "orderedList", "blockquote", "signature"];

    public static IReadOnlySet<string> NodeTypes { get; } = new HashSet<string>(NodeAttributes.Keys, StringComparer.Ordinal);

    /// <summary>傳回第一個違反 schema 的地方；完全符合時傳回 null。</summary>
    public static string? Validate(JsonElement doc) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty("type", out JsonElement type) && type.GetString() == "doc"
            ? ValidateNode(doc, "doc")
            : "the root is not a doc node";

    private static string? ValidateNode(JsonElement node, string path)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            return $"{path}: not a node";
        }

        string type = typeElement.GetString()!;
        if (!NodeAttributes.TryGetValue(type, out string[]? attributes))
        {
            return $"{path}: unknown node type '{type}'";
        }

        foreach (JsonProperty property in node.EnumerateObject())
        {
            if (property.Name is not ("type" or "attrs" or "content" or "marks" or "text"))
            {
                return $"{path}: unknown key '{property.Name}'";
            }
        }

        if (node.TryGetProperty("attrs", out JsonElement attrs))
        {
            string? unknown = attrs.EnumerateObject().Select(attribute => attribute.Name).FirstOrDefault(name => !attributes.Contains(name));
            if (unknown is not null)
            {
                return $"{path}: unknown attribute '{unknown}' on {type}";
            }
        }

        if (type == "text")
        {
            if (!node.TryGetProperty("text", out JsonElement text) || text.ValueKind != JsonValueKind.String || text.GetString()!.Length == 0)
            {
                return $"{path}: text node without text";
            }

            return node.TryGetProperty("marks", out JsonElement marks) ? ValidateMarks(marks, path) : null;
        }

        if (node.TryGetProperty("marks", out _) || node.TryGetProperty("text", out _))
        {
            return $"{path}: only text nodes carry marks or text";
        }

        if (!node.TryGetProperty("content", out JsonElement content))
        {
            return null;
        }

        int index = 0;
        foreach (JsonElement child in content.EnumerateArray())
        {
            string childPath = $"{path}/{index++}";
            string? childType = child.ValueKind == JsonValueKind.Object && child.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
            bool allowed = type switch
            {
                "doc" or "blockquote" => BlockTypes.Contains(childType),
                "paragraph" => childType is "text" or "hardBreak",
                "bulletList" or "orderedList" => childType == "listItem",
                "listItem" => BlockTypes.Contains(childType) && childType != "signature",
                _ => false,
            };
            if (!allowed)
            {
                return $"{childPath}: {childType ?? "?"} is not allowed inside {type}";
            }

            string? problem = ValidateNode(child, childPath);
            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? ValidateMarks(JsonElement marks, string path)
    {
        foreach (JsonElement mark in marks.EnumerateArray())
        {
            string? type = mark.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
            if (type is null || !MarkTypes.Contains(type))
            {
                return $"{path}: unknown mark '{type}'";
            }

            if (type == "link")
            {
                string? href = mark.TryGetProperty("attrs", out JsonElement attrs) && attrs.TryGetProperty("href", out JsonElement h) ? h.GetString() : null;
                if (href is null || !(href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
                {
                    return $"{path}: unsafe link '{href}'";
                }

                if (attrs.EnumerateObject().Any(attribute => attribute.Name != "href"))
                {
                    return $"{path}: unknown link attribute";
                }
            }
            else if (mark.TryGetProperty("attrs", out JsonElement other) && other.EnumerateObject().Any())
            {
                return $"{path}: {type} carries attributes";
            }
        }

        return null;
    }
}
