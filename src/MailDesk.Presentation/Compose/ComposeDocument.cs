using System.Text.Json;

namespace MailDesk.Presentation.Compose;

/// <summary>引文節點中撰寫檢視需要的部分。</summary>
/// <param name="SourceMessageId">來源的 Message-ID（引文顯示的鍵）。</param>
/// <param name="Html">保存的 HTML（以 <c>cid:</c> 參照內嵌圖片）；來源只有純文字時是空字串。</param>
internal sealed record ComposeQuote(string SourceMessageId, string Html);

/// <summary>讀取編輯器文件模型中的具型別節點（只讀，不修改文件；文件的修改一律經由編輯器的命令）。</summary>
internal static class ComposeDocument
{
    /// <summary>文件中簽名節點的識別碼（臨時簽名是空字串）；沒有簽名或文件無法解析時為 <see langword="null"/>。</summary>
    public static string? SignatureId(string? documentJson) =>
        FindNode(documentJson, "signature") is { } attributes && attributes.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;

    /// <summary>文件中的引文；沒有引文或文件無法解析時為 <see langword="null"/>。</summary>
    public static ComposeQuote? Quote(string? documentJson)
    {
        if (FindNode(documentJson, "quote") is not { } attributes)
        {
            return null;
        }

        string source = attributes.TryGetProperty("sourceMessageId", out JsonElement id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : string.Empty;
        string html = attributes.TryGetProperty("html", out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        return new ComposeQuote(source, html);
    }

    private static JsonElement? FindNode(string? documentJson, string type)
    {
        if (string.IsNullOrWhiteSpace(documentJson))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(documentJson);
            return Find(document.RootElement, type) is { } found ? found.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Find(JsonElement node, string type)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (node.TryGetProperty("type", out JsonElement kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == type)
        {
            return node.TryGetProperty("attrs", out JsonElement attributes) && attributes.ValueKind == JsonValueKind.Object ? attributes : null;
        }

        if (node.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                if (Find(child, type) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }
}
