using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>主機端的閱讀頁協定：檢查頁面送來的訊息，並為每封郵件產生內容安全政策。</summary>
public static partial class ReaderProtocol
{
    public static readonly IReadOnlySet<string> PageMessageTypes =
        new HashSet<string>(StringComparer.Ordinal) { "ready", "frameLoaded", "frameResized", "frameMessage", "rejected" };

    /// <summary>僅供測試關閉內容安全政策時使用：不限制任何來源。</summary>
    public const string RelaxedCsp = "default-src * data: blob: 'unsafe-inline' 'unsafe-eval'";

    /// <summary>
    /// 一封郵件的內容安全政策：預設全部拒絕；圖片只允許這封郵件的權杖路徑，以及使用者對這封郵件明確允許的遠端網址；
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
            "frameLoaded" or "frameResized" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "id", "height")
                && BridgeEnvelope.IsString(message, "id", out string id)
                && MessageIdPattern().IsMatch(id)
                && BridgeEnvelope.IsNonNegativeInteger(message, "height"),
            "frameMessage" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "origin")
                && BridgeEnvelope.IsString(message, "origin", out _),
            "rejected" =>
                BridgeEnvelope.HasOnlyKeys(message, "type", "session", "revision", "reason", "rejectedType")
                && BridgeEnvelope.IsString(message, "reason", out _),
            _ => false,
        };
        return valid ? null : "invalid-payload";
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex MessageIdPattern();

    [GeneratedRegex("<meta http-equiv=\"Content-Security-Policy\"[^>]*>")]
    private static partial Regex TrustedPageCsp();
}
