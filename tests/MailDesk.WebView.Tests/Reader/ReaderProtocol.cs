using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>主機端的閱讀頁協定：檢查頁面送來的訊息，並提供測試使用的內容安全政策。</summary>
public static partial class ReaderProtocol
{
    public static readonly IReadOnlySet<string> PageMessageTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ready",
        "rejected",
        "toggleCard",
        "expandGroup",
        "showHidden",
        "noticeAction",
        "attachmentAction",
        "saveAllAttachments",
        "detailsToggled",
        "quoteToggled",
        "cardFocused",
        "cardAction",
        "findResult",
        "inviteAction",
        "inviteConflict",
        "inviteCalendar",
    };

    /// <summary>產品受信任頁面的內容安全政策（與閱讀頁 index.html 中的宣告相同）。</summary>
    public const string ProductTrustedPageCsp =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src http: https:; form-action 'none'; base-uri 'none'";

    /// <summary>
    /// 同一程序配置（關閉沙箱框架的程序隔離、內嵌資源由主機以權杖網址提供、允許的遠端圖片由主機代為取得）時的受信任頁面政策。
    /// 那個配置的實測（防護層的隔離、遠端圖片的放行、程序配置的比較）以這份政策載入閱讀頁，結果才與當時的紀錄可以比較。
    /// </summary>
    public const string SameProcessTrustedPageCsp =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' http: https:; frame-src 'none'; form-action 'none'; base-uri 'none'";

    /// <summary>產品每封郵件的框架政策：圖片只能是寫在框架文件內的 data: 網址。</summary>
    public const string FrameCsp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    /// <summary>僅供測試關閉內容安全政策時使用：不限制任何來源。</summary>
    public const string RelaxedCsp = "default-src * data: blob: 'unsafe-inline' 'unsafe-eval'";

    private static readonly string[] RejectReasons = ["malformed", "unknown-type", "wrong-session", "stale-revision", "invalid-payload", "composing"];
    private static readonly string[] RejectSources = ["host", "frame"];
    private static readonly string[] NoticeKinds = ["suspicious", "remoteContent", "truncated", "bodyUnavailable", "dataProblem"];
    private static readonly string[] AttachmentActions = ["open", "save", "cancel"];
    private static readonly string[] CardActions = ["reply", "replyAll", "forward", "more", "continueDraft", "discardDraft", "unsubscribe"];
    private static readonly string[] InviteActions =
    [
        "accept", "tentative", "decline", "export", "openLocation", "showNewer", "showInCalendar",
        "proposeNewTime", "acceptProposal", "declineProposal", "removeFromCalendar",
    ];

    /// <summary>
    /// 同一程序配置的每封郵件政策：預設全部拒絕；圖片只允許這封郵件的權杖路徑，以及使用者對這封郵件明確允許的遠端網址；
    /// 只允許行內樣式（郵件排版需要），不允許任何指令碼、字型、媒體、框架、連線與表單送出。
    /// </summary>
    public static string MessageCsp(string origin, string token, IEnumerable<string>? allowedRemote = null)
    {
        string images = string.Join(' ', [$"{origin}/res/{token}/", .. allowedRemote ?? []]);
        return $"default-src 'none'; img-src {images}; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";
    }

    /// <summary>測試專用：移除受信任頁面自己的內容安全政策。</summary>
    public static string RemoveTrustedPageCsp(string html) => TrustedPageCsp().Replace(html, string.Empty);

    /// <summary>測試專用：把受信任頁面的內容安全政策換成指定的政策，用來比較不同程序配置各自需要的政策。</summary>
    public static string ReplaceTrustedPageCsp(string html, string csp)
    {
        string replaced = TrustedPageCsp().Replace(html, $"<meta http-equiv=\"Content-Security-Policy\" content=\"{csp}\">", 1);
        return replaced != html ? replaced : throw new InvalidOperationException("The trusted page has no Content-Security-Policy element to replace.");
    }

    /// <summary>檢查一則頁面訊息；接受時傳回 null，否則傳回拒絕原因。</summary>
    public static string? Validate(JsonElement message, string session, long lastRevision)
    {
        if (!BridgeEnvelope.TryRead(message, session, PageMessageTypes, out string type, out long revision, out string? rejection))
        {
            return rejection;
        }

        if (revision < lastRevision)
        {
            return "stale-revision";
        }

        bool valid = type switch
        {
            "ready" => BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision"),
            "rejected" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "reason", "rejectedType", "source")
                && IsOneOf(message, "reason", RejectReasons)
                && message.TryGetProperty("rejectedType", out JsonElement rejectedType)
                && (rejectedType.ValueKind == JsonValueKind.Null || (rejectedType.ValueKind == JsonValueKind.String && rejectedType.GetString()!.Length <= 64))
                && IsOneOf(message, "source", RejectSources),
            "toggleCard" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "expanded")
                && IsIdentifier(message, "messageId")
                && IsBoolean(message, "expanded"),
            "expandGroup" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "threadId", "groupId")
                && IsIdentifier(message, "threadId")
                && IsIdentifier(message, "groupId"),
            "showHidden" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "threadId")
                && IsIdentifier(message, "threadId"),
            "noticeAction" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "kind", "action")
                && IsIdentifier(message, "messageId")
                && IsOneOf(message, "kind", NoticeKinds)
                && IsIdentifier(message, "action"),
            "attachmentAction" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "attachmentId", "action")
                && IsIdentifier(message, "messageId")
                && IsIdentifier(message, "attachmentId")
                && IsOneOf(message, "action", AttachmentActions),
            "saveAllAttachments" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId")
                && IsIdentifier(message, "messageId"),
            "detailsToggled" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "open")
                && IsIdentifier(message, "messageId")
                && IsBoolean(message, "open"),
            "quoteToggled" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "expanded")
                && IsIdentifier(message, "messageId")
                && IsBoolean(message, "expanded"),
            "cardFocused" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId")
                && message.TryGetProperty("messageId", out JsonElement focused)
                && (focused.ValueKind == JsonValueKind.Null || IsIdentifier(message, "messageId")),
            "cardAction" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "action")
                && IsIdentifier(message, "messageId")
                && IsOneOf(message, "action", CardActions),
            "findResult" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "generation", "total", "current", "limitReached")
                && message.TryGetProperty("generation", out JsonElement generation) && generation.TryGetInt64(out long generationValue) && generationValue >= 0
                && message.TryGetProperty("total", out JsonElement total) && total.TryGetInt32(out int totalValue) && totalValue is >= 0 and <= 999
                && message.TryGetProperty("current", out JsonElement current)
                && (current.ValueKind == JsonValueKind.Null || (current.TryGetInt32(out int currentValue) && currentValue >= 1 && currentValue <= totalValue))
                && IsBoolean(message, "limitReached"),
            "inviteAction" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "action")
                && IsIdentifier(message, "messageId")
                && IsOneOf(message, "action", InviteActions),
            "inviteConflict" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "index")
                && IsIdentifier(message, "messageId")
                && message.TryGetProperty("index", out JsonElement index) && index.TryGetInt32(out int indexValue) && indexValue is >= 0 and < 3,
            "inviteCalendar" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "messageId", "add", "calendarId")
                && IsIdentifier(message, "messageId")
                && IsBoolean(message, "add")
                && IsIdentifier(message, "calendarId"),
            _ => false,
        };
        return valid ? null : "invalid-payload";
    }

    private static bool IsIdentifier(JsonElement message, string name) =>
        BridgeEnvelope.IsString(message, name, out string value) && IdentifierPattern().IsMatch(value);

    private static bool IsOneOf(JsonElement message, string name, string[] allowed) =>
        BridgeEnvelope.IsString(message, name, out string value) && allowed.Contains(value, StringComparer.Ordinal);

    private static bool IsBoolean(JsonElement message, string name) =>
        message.TryGetProperty(name, out JsonElement element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False;

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex("<meta http-equiv=\"Content-Security-Policy\"[^>]*>")]
    private static partial Regex TrustedPageCsp();
}
