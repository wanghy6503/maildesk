using System.IO;

namespace MailDesk.Desktop.Reading;

/// <summary>主機對閱讀區瀏覽器一個請求的回應。</summary>
/// <param name="StatusCode">200 或 403。</param>
/// <param name="ReasonPhrase">狀態的說明。</param>
/// <param name="Content">內容；403 時是空的。</param>
/// <param name="Headers">回應標頭，以 CRLF 分隔，可以直接交給瀏覽器建立回應。</param>
/// <param name="Refusal">拒絕的原因；200 時為 <see langword="null"/>。</param>
public sealed record ReaderAssetResponse(int StatusCode, string ReasonPhrase, byte[] Content, string Headers, ReaderAssetRefusal? Refusal);

/// <summary>主機拒絕一個請求的原因。</summary>
public enum ReaderAssetRefusal
{
    /// <summary>不是 GET。</summary>
    Method,

    /// <summary>不是受信任頁面的來源，或請求帶著其他來源的 <c>Origin</c>。</summary>
    Origin,

    /// <summary>路徑不在資產資料夾內、含有不允許的字元，或檔案不存在。</summary>
    Path,

    /// <summary>不是受信任頁面會用到的檔案類型。</summary>
    Type,
}

/// <summary>
/// 受信任閱讀頁的資產：以請求處理常式從資產資料夾提供，逐一決定每個請求並加上標頭。
/// 只接受 GET 與受信任頁面自己的來源；路徑解碼並正規化後必須仍在資產資料夾內；其他請求一律 403。
/// 所有回應帶 <c>X-Content-Type-Options: nosniff</c>、<c>Cache-Control: no-store</c>、<c>Referrer-Policy: no-referrer</c>；
/// HTML 文件另外帶受信任頁面的內容安全政策。
/// </summary>
public sealed class ReaderAssets
{
    private const string CommonHeaders = "X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
    };

    private readonly string _root;

    /// <param name="folder">資產資料夾，通常是輸出目錄的 <c>web\reader</c>。</param>
    public ReaderAssets(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    /// <summary>決定一個請求的回應。</summary>
    /// <param name="method">請求的方法。</param>
    /// <param name="uri">請求的網址。</param>
    /// <param name="origin">請求的 <c>Origin</c> 標頭；沒有時為 <see langword="null"/>。</param>
    public ReaderAssetResponse Respond(string method, string uri, string? origin)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(uri);
        if (!string.Equals(method, "GET", StringComparison.Ordinal))
        {
            return Refuse(ReaderAssetRefusal.Method);
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? address)
            || address.Scheme != Uri.UriSchemeHttps
            || !string.Equals(address.IdnHost, ReaderBrowser.HostName, StringComparison.OrdinalIgnoreCase)
            || !address.IsDefaultPort
            || address.UserInfo.Length > 0
            || (origin is not null && !string.Equals(origin, ReaderBrowser.Origin, StringComparison.Ordinal)))
        {
            return Refuse(ReaderAssetRefusal.Origin);
        }

        // 瀏覽器已經處理過點區段；解碼後的反斜線、冒號（磁碟機與替代資料流）與 NUL 都可能讓路徑離開資料夾，一律拒絕
        string path = Uri.UnescapeDataString(address.AbsolutePath);
        if (path.AsSpan().IndexOfAny('\\', ':', '\0') >= 0)
        {
            return Refuse(ReaderAssetRefusal.Path);
        }

        string relative = path == "/" ? "index.html" : path.TrimStart('/');
        string file = Path.GetFullPath(Path.Combine(_root, relative));
        if (!file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            return Refuse(ReaderAssetRefusal.Path);
        }

        if (!ContentTypes.TryGetValue(Path.GetExtension(file), out string? contentType))
        {
            return Refuse(ReaderAssetRefusal.Type);
        }

        string headers = $"Content-Type: {contentType}\r\n{CommonHeaders}";
        if (contentType.StartsWith("text/html", StringComparison.Ordinal))
        {
            headers += $"\r\nContent-Security-Policy: {ReaderBrowser.TrustedPageContentSecurityPolicy}";
        }

        byte[] content;
        try
        {
            content = File.ReadAllBytes(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Refuse(ReaderAssetRefusal.Path);
        }

        return new ReaderAssetResponse(200, "OK", content, headers, null);
    }

    private static ReaderAssetResponse Refuse(ReaderAssetRefusal refusal) => new(403, "Forbidden", [], CommonHeaders, refusal);
}
