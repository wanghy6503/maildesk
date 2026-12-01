using System.Text.Json;
using System.Text.RegularExpressions;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 主機端對頁面訊息外框的檢查，與頁面端的規則相同：型別在白名單內、工作階段相符、修訂編號是非負整數，
/// 而且不得比主機已接受的最後一則訊息舊。內容欄位由各信任區的協定類別檢查。
/// </summary>
public static partial class BridgeEnvelope
{
    public static bool TryRead(
        JsonElement message,
        string session,
        IReadOnlySet<string> knownTypes,
        out string type,
        out long revision,
        out string? rejection)
    {
        type = string.Empty;
        revision = -1;
        rejection = null;
        if (message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("type", out JsonElement typeElement)
            || typeElement.ValueKind != JsonValueKind.String)
        {
            rejection = "malformed";
            return false;
        }

        type = typeElement.GetString() ?? string.Empty;
        if (!knownTypes.Contains(type))
        {
            rejection = "unknown-type";
            return false;
        }

        if (!message.TryGetProperty("session", out JsonElement sessionElement)
            || sessionElement.ValueKind != JsonValueKind.String
            || !SessionPattern().IsMatch(sessionElement.GetString() ?? string.Empty)
            || !message.TryGetProperty("revision", out JsonElement revisionElement)
            || revisionElement.ValueKind != JsonValueKind.Number
            || !revisionElement.TryGetInt64(out revision)
            || revision < 0)
        {
            rejection = "malformed";
            return false;
        }

        if (sessionElement.GetString() != session)
        {
            rejection = "wrong-session";
            return false;
        }

        return true;
    }

    /// <summary>物件只含列出的欄位；未知欄位代表格式不符，整則拒絕。</summary>
    public static bool HasOnlyKeys(JsonElement message, params string[] allowed) =>
        message.EnumerateObject().All(property => allowed.Contains(property.Name, StringComparer.Ordinal));

    public static bool IsString(JsonElement message, string name, out string value)
    {
        value = string.Empty;
        if (message.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return true;
        }

        return false;
    }

    public static bool IsNonNegativeInteger(JsonElement message, string name) =>
        message.TryGetProperty(name, out JsonElement element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt64(out long value)
        && value >= 0;

    public static string NewSessionId() => Guid.NewGuid().ToString("N");

    [GeneratedRegex("^[A-Za-z0-9-]{8,64}$")]
    private static partial Regex SessionPattern();
}
