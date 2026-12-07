using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 測試用的主機端編輯器協定：檢查編輯器送來的每一則訊息。每則訊息都帶型別與工作階段；
/// 文件變更（changed）的修訂必須嚴格遞增，內容（content）的修訂必須等於最後一次變更的修訂。
/// 文件內容必須完全符合編輯器的 schema。
/// </summary>
public static partial class EditorProtocol
{
    public static readonly IReadOnlySet<string> EditorMessageTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ready", "changed", "content", "selection", "selectedText", "composition", "pasteReport", "importReport", "imagePasted", "filesDropped", "focusLeave", "requestConfirm", "rejected",
    };

    private static readonly string[] RejectReasons = ["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "composing", "not-initialized"];

    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

    /// <summary>檢查一則編輯器訊息；接受時傳回 null，否則傳回拒絕原因。</summary>
    public static string? Validate(JsonElement message, string session, long lastRevision)
    {
        if (message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("type", out JsonElement typeElement)
            || typeElement.ValueKind != JsonValueKind.String)
        {
            return "invalid-payload";
        }

        string type = typeElement.GetString()!;
        if (!EditorMessageTypes.Contains(type))
        {
            return "unknown-type";
        }

        if (!BridgeEnvelope.IsString(message, "session", out string messageSession))
        {
            return "invalid-payload";
        }

        if (messageSession != session)
        {
            return "wrong-session";
        }

        long revision = message.TryGetProperty("revision", out JsonElement revisionElement) && revisionElement.ValueKind == JsonValueKind.Number && revisionElement.TryGetInt64(out long value) ? value : -1;
        if (type == "changed" && revision >= 0 && revision <= lastRevision)
        {
            return "stale-revision";
        }

        if (type is "content" or "selectedText" && revision >= 0 && revision < lastRevision)
        {
            return "stale-revision";
        }

        bool valid = type switch
        {
            "ready" or "filesDropped" => BridgeEnvelope.HasOnlyKeys(message, "type", "session"),
            "changed" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "origin")
                && revision > lastRevision
                && IsOneOf(message, "origin", "user", "host"),
            "content" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "requestId", "revision", "doc", "html", "text", "userText", "unfilledVariables")
                && revision == lastRevision
                && BridgeEnvelope.IsString(message, "requestId", out string requestId)
                && RequestIdPattern().IsMatch(requestId)
                && DocumentSchema.Validate(message.GetProperty("doc")) is null
                && BridgeEnvelope.IsString(message, "html", out _)
                && BridgeEnvelope.IsString(message, "text", out _)
                && BridgeEnvelope.IsString(message, "userText", out _)
                && BridgeEnvelope.IsNonNegativeInteger(message, "unfilledVariables"),
            "selection" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "focused", "marks", "color", "size", "align", "blocks", "link", "canUndo", "canRedo", "inVariable")
                && IsBoolean(message, "focused") && IsBoolean(message, "canUndo") && IsBoolean(message, "canRedo") && IsBoolean(message, "inVariable")
                && IsNameList(message, "marks", DocumentSchema.MarkTypes)
                && IsNameList(message, "blocks", DocumentSchema.NodeTypes)
                && IsNullOr(message, "color", DocumentSchema.Colors)
                && IsNullOr(message, "size", ["small", "large", "huge"])
                && IsNullOr(message, "align", ["left", "center", "right"])
                && (message.GetProperty("link").ValueKind == JsonValueKind.Null || (BridgeEnvelope.IsString(message, "link", out string href) && DocumentSchema.IsAllowedHref(href))),
            "selectedText" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "requestId", "revision", "from", "to", "text", "whole")
                && revision == lastRevision
                && BridgeEnvelope.IsString(message, "requestId", out string rangeId)
                && RequestIdPattern().IsMatch(rangeId)
                && BridgeEnvelope.IsNonNegativeInteger(message, "from")
                && BridgeEnvelope.IsNonNegativeInteger(message, "to")
                && message.GetProperty("from").GetInt64() <= message.GetProperty("to").GetInt64()
                && BridgeEnvelope.IsString(message, "text", out _)
                && IsBoolean(message, "whole"),
            "composition" => BridgeEnvelope.HasOnlyKeys(message, "type", "session", "composing") && IsBoolean(message, "composing"),
            "pasteReport" or "importReport" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "flattenedTables", "droppedImages", "droppedElements")
                && BridgeEnvelope.IsNonNegativeInteger(message, "flattenedTables")
                && BridgeEnvelope.IsNonNegativeInteger(message, "droppedImages")
                && BridgeEnvelope.IsNonNegativeInteger(message, "droppedElements"),
            "imagePasted" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "name", "mimeType", "data")
                && BridgeEnvelope.IsString(message, "name", out string name) && name.Length is > 0 and <= 255
                && IsOneOf(message, "mimeType", ImageTypes)
                && BridgeEnvelope.IsString(message, "data", out string data) && data.Length > 0 && Base64Pattern().IsMatch(data),
            "focusLeave" => BridgeEnvelope.HasOnlyKeys(message, "type", "session", "direction") && IsOneOf(message, "direction", "next", "previous"),
            "requestConfirm" => BridgeEnvelope.HasOnlyKeys(message, "type", "session", "action") && IsOneOf(message, "action", "makeQuoteEditable"),
            "rejected" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "reason", "rejectedType")
                && IsOneOf(message, "reason", RejectReasons)
                && message.GetProperty("rejectedType").ValueKind is JsonValueKind.String or JsonValueKind.Null,
            _ => false,
        };
        return valid ? null : "invalid-payload";
    }

    private static bool IsBoolean(JsonElement message, string name) =>
        message.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool IsOneOf(JsonElement message, string name, params string[] allowed) =>
        BridgeEnvelope.IsString(message, name, out string value) && allowed.Contains(value, StringComparer.Ordinal);

    private static bool IsNullOr(JsonElement message, string name, IEnumerable<string> allowed) =>
        message.TryGetProperty(name, out JsonElement value)
        && (value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && allowed.Contains(value.GetString(), StringComparer.Ordinal)));

    private static bool IsNameList(JsonElement message, string name, IReadOnlySet<string> allowed) =>
        message.TryGetProperty(name, out JsonElement list)
        && list.ValueKind == JsonValueKind.Array
        && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && allowed.Contains(item.GetString()!));

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex RequestIdPattern();

    [GeneratedRegex("^[A-Za-z0-9+/]+={0,2}$")]
    private static partial Regex Base64Pattern();
}

/// <summary>
/// 編輯器文件模型的允許清單（與頁面端的 schema 一致）：未知的節點、標記或屬性、不合格的屬性值、
/// 不安全的連結網址，以及具型別區塊的數量與位置錯誤，都代表文件不符合 schema。
/// </summary>
public static class DocumentSchema
{
    public static readonly IReadOnlySet<string> MarkTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "bold", "italic", "underline", "strike", "code", "link", "textColor", "fontSize",
    };

    public static readonly IReadOnlyList<string> Colors = ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"];

    private static readonly Dictionary<string, string[]> NodeAttributes = new(StringComparer.Ordinal)
    {
        ["doc"] = [],
        ["paragraph"] = ["align", "indent"],
        ["text"] = [],
        ["hardBreak"] = [],
        ["templateVariable"] = ["name"],
        ["bulletList"] = [],
        ["orderedList"] = ["start"],
        ["listItem"] = [],
        ["blockquote"] = [],
        ["codeBlock"] = [],
        ["horizontalRule"] = [],
        ["table"] = [],
        ["tableRow"] = [],
        ["tableCell"] = ["colspan", "rowspan"],
        ["tableHeader"] = ["colspan", "rowspan"],
        ["image"] = ["cid", "alt", "width", "height"],
        ["signature"] = ["id", "html", "text"],
        ["quote"] = ["sourceMessageId", "kind", "attribution", "html", "text", "collapsed"],
        ["forwardHeader"] = ["title", "rows"],
    };

    private static readonly string[] FlowTypes = ["paragraph", "bulletList", "orderedList", "blockquote", "codeBlock", "horizontalRule", "image"];

    private static readonly string[] BlockTypes = [.. FlowTypes, "table"];

    private static readonly string[] TypedTypes = ["signature", "quote", "forwardHeader"];

    private static readonly string[] InlineTypes = ["text", "hardBreak", "templateVariable"];

    public static IReadOnlySet<string> NodeTypes { get; } = new HashSet<string>(NodeAttributes.Keys, StringComparer.Ordinal);

    public static bool IsAllowedHref(string href) =>
        href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    /// <summary>傳回第一個違反 schema 的地方；完全符合時傳回 null。</summary>
    public static string? Validate(JsonElement doc)
    {
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty("type", out JsonElement type) || type.GetString() != "doc")
        {
            return "the root is not a doc node";
        }

        return ValidateNode(doc, "doc") ?? ValidateTypedBlocks(doc);
    }

    private static string? ValidateTypedBlocks(JsonElement doc)
    {
        JsonElement[] blocks = doc.TryGetProperty("content", out JsonElement content) ? [.. content.EnumerateArray()] : [];
        string[] types = [.. blocks.Select(block => block.GetProperty("type").GetString()!)];
        foreach (string typed in TypedTypes)
        {
            if (types.Count(name => name == typed) > 1)
            {
                return $"more than one {typed}";
            }
        }

        int header = Array.IndexOf(types, "forwardHeader");
        return header >= 0 && (header + 1 >= types.Length || types[header + 1] != "quote") ? "the forward header is not right before the quote" : null;
    }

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
            foreach (JsonProperty attribute in attrs.EnumerateObject())
            {
                if (!attributes.Contains(attribute.Name) || !IsValidAttribute(type, attribute.Name, attribute.Value))
                {
                    return $"{path}: invalid attribute '{attribute.Name}' on {type}";
                }
            }
        }

        if (node.TryGetProperty("marks", out JsonElement marks))
        {
            if (!InlineTypes.Contains(type))
            {
                return $"{path}: only inline nodes carry marks";
            }

            string? problem = ValidateMarks(marks, path);
            if (problem is not null)
            {
                return problem;
            }
        }

        if (type == "text")
        {
            return node.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String && text.GetString()!.Length > 0
                ? null
                : $"{path}: text node without text";
        }

        if (node.TryGetProperty("text", out _))
        {
            return $"{path}: only text nodes carry text";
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
                "doc" => BlockTypes.Contains(childType) || TypedTypes.Contains(childType),
                "blockquote" or "listItem" => BlockTypes.Contains(childType),
                "tableCell" or "tableHeader" => FlowTypes.Contains(childType),
                "paragraph" => InlineTypes.Contains(childType),
                "codeBlock" => childType == "text" && !child.TryGetProperty("marks", out _),
                "bulletList" or "orderedList" => childType == "listItem",
                "table" => childType == "tableRow",
                "tableRow" => childType is "tableCell" or "tableHeader",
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

    private static string? Str(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static bool IsValidAttribute(string type, string name, JsonElement value) => (type, name) switch
    {
        ("paragraph", "align") => Str(value) is "left" or "center" or "right",
        ("paragraph", "indent") => Int(value) is >= 0 and <= 4,
        ("orderedList", "start") or (_, "colspan") or (_, "rowspan") => Int(value) >= 1,
        ("image", "width") or ("image", "height") => value.ValueKind == JsonValueKind.Null || Int(value) >= 1,
        ("quote", "kind") => Str(value) is "reply" or "forward",
        ("quote", "collapsed") => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        ("forwardHeader", "rows") => value.ValueKind == JsonValueKind.Array,
        _ => value.ValueKind == JsonValueKind.String,
    };

    private static string? ValidateMarks(JsonElement marks, string path)
    {
        foreach (JsonElement mark in marks.EnumerateArray())
        {
            string? type = mark.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
            if (type is null || !MarkTypes.Contains(type))
            {
                return $"{path}: unknown mark '{type}'";
            }

            JsonProperty[] attributes = mark.TryGetProperty("attrs", out JsonElement attrs) ? [.. attrs.EnumerateObject()] : [];
            bool valid = type switch
            {
                "link" => attributes.Length == 1 && attributes[0].Name == "href" && IsAllowedHref(Str(attributes[0].Value) ?? string.Empty),
                "textColor" => attributes.Length == 1 && attributes[0].Name == "color" && Colors.Contains(Str(attributes[0].Value)),
                "fontSize" => attributes.Length == 1 && attributes[0].Name == "size" && Str(attributes[0].Value) is "small" or "large" or "huge",
                _ => attributes.Length == 0,
            };
            if (!valid)
            {
                return $"{path}: invalid attributes on mark '{type}'";
            }
        }

        return null;
    }
}
