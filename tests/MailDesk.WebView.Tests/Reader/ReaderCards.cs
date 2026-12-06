using System.Text.Json.Nodes;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>測試用的卡片資料，欄位與閱讀頁協定中 showThread 的卡片相同（與閱讀頁的協定範例檔一致）。</summary>
public static class ReaderCards
{
    /// <summary>一張以沙箱框架顯示內容的卡片。</summary>
    public static JsonObject Frame(
        string messageId,
        string html,
        string csp,
        bool expanded = true,
        string colorMode = "originalOnPaper",
        string sender = "寄件者",
        JsonArray? notices = null,
        JsonArray? attachments = null) => new()
        {
            ["kind"] = "card",
            ["messageId"] = messageId,
            ["expanded"] = expanded,
            ["collapsible"] = true,
            ["draft"] = false,
            ["conflict"] = null,
            ["sender"] = sender,
            ["senderAddress"] = "sender@example.com",
            ["avatar"] = new JsonObject { ["text"] = "寄", ["color"] = "identity-1" },
            ["snippet"] = "摘要",
            ["hasAttachments"] = attachments is { Count: > 0 },
            ["time"] = "下午 2:32",
            ["fullTime"] = "2026年12月2日 週三 下午 2:32",
            ["recipients"] = "寄給 我",
            ["details"] = new JsonArray(),
            ["warnings"] = new JsonArray(),
            ["notices"] = notices ?? [],
            ["invite"] = null,
            ["attachments"] = attachments ?? [],
            ["actions"] = new JsonArray(),
            ["body"] = new JsonObject
            {
                ["kind"] = "frame",
                ["frameContent"] = html,
                ["frameCsp"] = csp,
                ["hasQuote"] = false,
                ["quoteCollapsed"] = false,
                ["colorMode"] = colorMode,
            },
        };

    public static JsonObject Notice(string kind, string text, params (string Id, string Label)[] actions) => new()
    {
        ["kind"] = kind,
        ["text"] = text,
        ["details"] = new JsonArray(),
        ["actions"] = new JsonArray([.. actions.Select(action => (JsonNode)new JsonObject { ["id"] = action.Id, ["label"] = action.Label })]),
    };

    public static JsonObject Attachment(string id, string name, string state = "notDownloaded") => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["size"] = "12 KB",
        ["state"] = state,
        ["progress"] = null,
        ["icon"] = "document",
    };
}
