using System.IO;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Desktop.Compose;

/// <summary>主機對編輯器瀏覽器一個請求的回應。</summary>
/// <param name="StatusCode">200 或 403。</param>
/// <param name="ReasonPhrase">狀態的說明。</param>
/// <param name="Content">內容；403 時是空的。</param>
/// <param name="Headers">回應標頭，以 CRLF 分隔，可以直接交給瀏覽器建立回應。</param>
/// <param name="Refusal">拒絕的原因；200 時為 <see langword="null"/>。</param>
public sealed record ComposeResponse(int StatusCode, string ReasonPhrase, byte[] Content, string Headers, ComposeRefusal? Refusal);

/// <summary>主機拒絕一個請求的原因。</summary>
public enum ComposeRefusal
{
    /// <summary>不是 GET。</summary>
    Method,

    /// <summary>不是編輯器頁面或內嵌圖片的主機，或請求帶著其他來源的 <c>Origin</c>（包含所有對外的請求）。</summary>
    Origin,

    /// <summary>路徑不在資產資料夾內、含有不允許的字元，或檔案不存在。</summary>
    Path,

    /// <summary>不是編輯器頁面會用到的檔案類型。</summary>
    Type,

    /// <summary>圖片不是目前工作階段登記過的，或內容不是 PNG、GIF、JPEG、WebP，或無法讀取。</summary>
    Image,
}

/// <summary>
/// 編輯器瀏覽器所有請求的回應：編輯器頁面的資產（由資產資料夾提供）與目前工作階段登記過的內嵌圖片；其他請求一律 403。
/// 只接受 GET；資產只接受編輯器頁面自己的來源，路徑解碼並正規化後必須仍在資產資料夾內；圖片的路徑是 <c>/&lt;工作階段&gt;/&lt;代號&gt;</c>，
/// 格式依內容判斷。所有回應帶 <c>X-Content-Type-Options: nosniff</c>、<c>Cache-Control: no-store</c>、<c>Referrer-Policy: no-referrer</c>；
/// HTML 文件另外帶編輯器頁面的內容安全政策。
/// </summary>
public sealed class ComposeAssets
{
    /// <summary>一張內嵌圖片的位元組上限，與一份草稿所有附件的總和上限相同。</summary>
    public const int MaxImageBytes = 25_000_000;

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
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
    };

    private readonly string _root;

    /// <param name="folder">資產資料夾，通常是輸出目錄的 <c>web\editor</c>。</param>
    public ComposeAssets(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    /// <summary>決定一個請求的回應。</summary>
    /// <param name="method">請求的方法。</param>
    /// <param name="uri">請求的網址。</param>
    /// <param name="origin">請求的 <c>Origin</c> 標頭；沒有時為 <see langword="null"/>。</param>
    /// <param name="images">以網址中的工作階段與代號找出登記過的圖片；找不到時傳回 <see langword="null"/>。</param>
    public ComposeResponse Respond(string method, string uri, string? origin, Func<string, string, ComposeEditorImage?> images)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(images);
        if (!string.Equals(method, "GET", StringComparison.Ordinal))
        {
            return Refuse(ComposeRefusal.Method);
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? address)
            || address.Scheme != Uri.UriSchemeHttps
            || !address.IsDefaultPort
            || address.UserInfo.Length > 0
            || (origin is not null && !string.Equals(origin, ComposeBrowser.Origin, StringComparison.Ordinal)))
        {
            return Refuse(ComposeRefusal.Origin);
        }

        if (string.Equals(address.IdnHost, ComposeBrowser.ImageHostName, StringComparison.OrdinalIgnoreCase))
        {
            return RespondImage(address, images);
        }

        if (!string.Equals(address.IdnHost, ComposeBrowser.HostName, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(ComposeRefusal.Origin);
        }

        // 瀏覽器已經處理過點區段；解碼後的反斜線、冒號（磁碟機與替代資料流）與 NUL 都可能讓路徑離開資料夾，一律拒絕
        string path = Uri.UnescapeDataString(address.AbsolutePath);
        if (path.AsSpan().IndexOfAny('\\', ':', '\0') >= 0)
        {
            return Refuse(ComposeRefusal.Path);
        }

        string relative = path == "/" ? "index.html" : path.TrimStart('/');
        string file = Path.GetFullPath(Path.Combine(_root, relative));
        if (!file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            return Refuse(ComposeRefusal.Path);
        }

        if (!ContentTypes.TryGetValue(Path.GetExtension(file), out string? contentType))
        {
            return Refuse(ComposeRefusal.Type);
        }

        string headers = $"Content-Type: {contentType}\r\n{CommonHeaders}";
        if (contentType.StartsWith("text/html", StringComparison.Ordinal))
        {
            headers += $"\r\nContent-Security-Policy: {ComposeBrowser.ContentSecurityPolicy}";
        }

        try
        {
            return new ComposeResponse(200, "OK", File.ReadAllBytes(file), headers, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Refuse(ComposeRefusal.Path);
        }
    }

    private static ComposeResponse RespondImage(Uri address, Func<string, string, ComposeEditorImage?> images)
    {
        string[] segments = address.AbsolutePath.Split('/');
        if (segments.Length != 3
            || segments[0].Length != 0
            || address.Query.Length > 0
            || !ComposeEditorProtocol.IsSession(segments[1])
            || segments[2].Length == 0
            || images(segments[1], segments[2]) is not { } image
            || Read(image) is not { } content
            || ComposeEditorImage.SniffMimeType(content) is not { } contentType)
        {
            return Refuse(ComposeRefusal.Image);
        }

        return new ComposeResponse(200, "OK", content, $"Content-Type: {contentType}\r\n{CommonHeaders}", null);
    }

    private static byte[]? Read(ComposeEditorImage image)
    {
        if (image.FilePath is not { } path)
        {
            return image.Bytes.Length is > 0 and <= MaxImageBytes ? image.Bytes.ToArray() : null;
        }

        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length is > 0 and <= MaxImageBytes ? File.ReadAllBytes(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ComposeResponse Refuse(ComposeRefusal refusal) => new(403, "Forbidden", [], CommonHeaders, refusal);
}
