using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// 伺服器網址的解析與正規化。同一個資源在不同的回應中可能有不同的跳脫寫法（例如路徑中的 <c>@</c> 與 <c>%40</c>），
/// 所以所有網址在比較或回傳之前都轉成同一種形式：路徑的每一段先解除跳脫再以一致的規則跳脫，去掉片段。
/// </summary>
internal static class DavHref
{
    /// <summary>以 <paramref name="baseUri"/> 為基底把 <paramref name="href"/> 解析為正規化的絕對網址；無法解析時為 <see langword="null"/>。</summary>
    public static Uri? Resolve(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href.Trim(), out Uri? resolved) || !resolved.IsAbsoluteUri)
        {
            return null;
        }

        return Canonical(resolved);
    }

    /// <summary>正規化的絕對網址：scheme、使用者資訊、主機與連接埠照 <see cref="Uri"/> 的規則，路徑逐段重新跳脫，保留查詢字串，去掉片段。</summary>
    public static Uri Canonical(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException("The URL must be absolute.", nameof(uri));
        }

        string[] segments = uri.AbsolutePath.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            segments[i] = Uri.EscapeDataString(Uri.UnescapeDataString(segments[i]));
        }

        // 使用者資訊保留下來，讓來源檢查拒絕它，而不是默默去掉
        string text = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.UserInfo, UriFormat.UriEscaped) + string.Join('/', segments) + uri.Query;
        return new Uri(text, UriKind.Absolute);
    }

    /// <summary>兩個網址指的是同一個資源或集合：正規化之後相等，集合結尾的斜線不計。</summary>
    public static bool Same(Uri first, Uri second) =>
        string.Equals(TrimSlash(Canonical(first).AbsoluteUri), TrimSlash(Canonical(second).AbsoluteUri), StringComparison.Ordinal);

    /// <summary>以斜線結尾的集合網址，供組合集合中的資源網址。</summary>
    public static Uri AsCollection(Uri collection)
    {
        Uri canonical = Canonical(collection);
        return canonical.AbsolutePath.EndsWith('/') ? canonical : new Uri(canonical.GetLeftPart(UriPartial.Path) + "/" + canonical.Query);
    }

    /// <summary>報告本文中的 <c>href</c>：與請求的網址同一個伺服器時寫成絕對路徑，否則寫完整的網址。</summary>
    public static string ForRequestBody(Uri href, Uri requestUri)
    {
        Uri canonical = Canonical(href);
        return Uri.Compare(canonical, requestUri, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0
            ? canonical.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped)
            : canonical.AbsoluteUri;
    }

    private static string TrimSlash(string value) => value.Length > 1 && value.EndsWith('/') ? value[..^1] : value;
}

/// <summary>
/// 服務的來源：探索起點的可註冊網域；起點是 IP 位址時是那個位址本身（IP 位址沒有可註冊網域）。
/// 帳密只送往屬於來源的 https 網址，所以同一個組織的分割主機（例如 <c>contacts.example.com</c> 與
/// <c>p12-contacts.example.com</c>）可以使用，其他網域不行。
/// </summary>
internal sealed class DavOrigin
{
    private readonly string _host;
    private readonly bool _exactHost;

    private DavOrigin(string host, bool exactHost)
    {
        _host = host;
        _exactHost = exactHost;
    }

    /// <summary>以起點建立來源。</summary>
    /// <exception cref="DavException">起點不是絕對的 https 網址（<see cref="DavFailure.HttpsRequired"/>）。</exception>
    public static DavOrigin Of(Uri start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!IsHttps(start))
        {
            throw DavErrors.HttpsRequired();
        }

        bool ip = start.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;
        return ip ? new DavOrigin(start.IdnHost, exactHost: true) : new DavOrigin(RegistrableDomains.Of(start.IdnHost), exactHost: false);
    }

    /// <summary>網址可以帶著帳密送出：絕對的 https、沒有使用者資訊、主機屬於這個來源。</summary>
    public bool Contains(Uri url) =>
        IsHttps(url)
        && url.UserInfo.Length == 0
        && (_exactHost
            ? string.Equals(url.IdnHost, _host, StringComparison.OrdinalIgnoreCase)
            : _host.Length > 0 && string.Equals(RegistrableDomains.Of(url.IdnHost), _host, StringComparison.Ordinal));

    /// <summary>檢查網址；不能送出時擲出說明原因的例外。</summary>
    /// <exception cref="DavException">不是 https（<see cref="DavFailure.HttpsRequired"/>）或不屬於來源（<see cref="DavFailure.OutsideOrigin"/>）。</exception>
    public void Ensure(Uri url)
    {
        if (!IsHttps(url))
        {
            throw DavErrors.HttpsRequired();
        }

        if (!Contains(url))
        {
            throw DavErrors.OutsideOrigin();
        }
    }

    private static bool IsHttps(Uri url) => url.IsAbsoluteUri && string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
}
