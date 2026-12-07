using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

namespace MailDesk.Core.Ai;

/// <summary>基底網址不被接受的原因。</summary>
public enum AiEndpointAddressError
{
    /// <summary>空白。</summary>
    Empty,

    /// <summary>不是含 scheme 與主機的完整網址。</summary>
    NotAbsolute,

    /// <summary>scheme 不是 <c>https</c> 或 <c>http</c>。</summary>
    UnsupportedScheme,

    /// <summary>主機不是回送位址卻使用 <c>http</c>：郵件內容與金鑰會以明文離開這台電腦。</summary>
    InsecureRemote,

    /// <summary>含使用者資訊（<c>user:password@</c>）。</summary>
    UserInfo,

    /// <summary>含查詢字串。</summary>
    Query,

    /// <summary>含片段（<c>#</c>）。</summary>
    Fragment,

    /// <summary>含空白、控制字元或反斜線。</summary>
    InvalidCharacters,
}

/// <summary>
/// 正規化之後的端點基底網址：scheme 與主機是小寫、預設的連接埠省略、路徑去掉結尾的斜線，
/// 不含使用者資訊、查詢字串與片段；只有回送位址（<c>127.0.0.0/8</c>、<c>::1</c> 與 IPv4 對應的 IPv6、<c>localhost</c>）可以是 <c>http</c>。
/// 位置由主機推導：回送位址是本機，其他（包含區域網路的位址）一律是遠端。
/// </summary>
/// <remarks>
/// 同一個端點不論使用者怎麼輸入（大小寫、結尾斜線、預設連接埠）都得到相同的 <see cref="Normalized"/> 與 <see cref="Origin"/>，
/// 所以設定可以用文字比較來判斷「端點的來源是否改變」。
/// </remarks>
public sealed class AiEndpointAddress : IEquatable<AiEndpointAddress>
{
    private AiEndpointAddress(string normalized, string origin, string host, string path, bool isLoopback)
    {
        Normalized = normalized;
        Origin = origin;
        Host = host;
        Path = path;
        IsLoopback = isLoopback;
        BaseAddress = new Uri(normalized, UriKind.Absolute);
    }

    /// <summary>正規化的文字，例如 <c>https://api.example.com/v1</c>；設定中保存的就是它。</summary>
    public string Normalized { get; }

    /// <summary>
    /// 以 <see cref="Normalized"/> 建立的網址，交給配接器使用。<see cref="Uri"/> 會為沒有路徑的網址補上 <c>/</c>，
    /// 組合路徑時以 <see cref="Normalized"/> 加上 <c>/chat/completions</c> 等，不要直接以相對網址合併。
    /// </summary>
    public Uri BaseAddress { get; }

    /// <summary>來源：scheme、主機與連接埠（預設的連接埠省略），例如 <c>https://api.example.com</c>；金鑰與同意都綁定它。</summary>
    public string Origin { get; }

    /// <summary>
    /// 主機（IPv6 含方括號）；同意的畫面與設定的清單顯示它。檢視將送出的內容顯示 <see cref="Origin"/> 加上請求的路徑，
    /// 讓同一台電腦上不同連接埠或不同 scheme 的端點也分得出來。
    /// </summary>
    public string Host { get; }

    /// <summary>基底的路徑，沒有結尾的斜線；沒有路徑時是空字串。</summary>
    public string Path { get; }

    /// <summary>主機是回送位址：本機端點，不需要外傳的同意，可以是 <c>http</c>。</summary>
    public bool IsLoopback { get; }

    /// <summary>剖析並正規化使用者輸入的基底網址。</summary>
    /// <param name="text">輸入的文字；前後的空白會被去掉。</param>
    /// <param name="address">成功時是正規化的結果。</param>
    /// <param name="error">失敗時的原因。</param>
    public static bool TryParse(string? text, [NotNullWhen(true)] out AiEndpointAddress? address, out AiEndpointAddressError error)
    {
        address = null;
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = AiEndpointAddressError.Empty;
            return false;
        }

        if (trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\'))
        {
            error = AiEndpointAddressError.InvalidCharacters;
            return false;
        }

        // 網址的其他部分不會合法地含有這兩個字元，直接檢查原文比依賴剖析器對空查詢與空片段的處理可靠
        if (trimmed.Contains('#', StringComparison.Ordinal))
        {
            error = AiEndpointAddressError.Fragment;
            return false;
        }

        if (trimmed.Contains('?', StringComparison.Ordinal))
        {
            error = AiEndpointAddressError.Query;
            return false;
        }

        int separator = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0 || !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            error = AiEndpointAddressError.NotAbsolute;
            return false;
        }

        string scheme = uri.Scheme;
        if (scheme != Uri.UriSchemeHttps && scheme != Uri.UriSchemeHttp)
        {
            error = AiEndpointAddressError.UnsupportedScheme;
            return false;
        }

        // 使用者資訊可能被剖析器吸收成空字串（例如「@host」），所以也檢查原文的授權部分
        int authorityEnd = trimmed.IndexOf('/', separator + 3);
        string authority = authorityEnd < 0 ? trimmed[(separator + 3)..] : trimmed[(separator + 3)..authorityEnd];
        if (uri.UserInfo.Length > 0 || authority.Contains('@', StringComparison.Ordinal))
        {
            error = AiEndpointAddressError.UserInfo;
            return false;
        }

        if (uri.Host.Length == 0)
        {
            error = AiEndpointAddressError.NotAbsolute;
            return false;
        }

        bool loopback = IsLoopbackHost(uri);
        if (scheme == Uri.UriSchemeHttp && !loopback)
        {
            error = AiEndpointAddressError.InsecureRemote;
            return false;
        }

        string host = uri.HostNameType == UriHostNameType.Dns ? uri.IdnHost : uri.Host;
        string port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        string origin = scheme + "://" + host + port;
        string path = uri.AbsolutePath.TrimEnd('/');
        address = new AiEndpointAddress(origin + path, origin, host, path, loopback);
        error = default;
        return true;
    }

    /// <summary>剖析並正規化基底網址。</summary>
    /// <exception cref="AiEndpointAddressException">網址不被接受；<see cref="AiEndpointAddressException.Error"/> 說明原因。</exception>
    public static AiEndpointAddress Parse(string? text) =>
        TryParse(text, out AiEndpointAddress? address, out AiEndpointAddressError error) ? address : throw new AiEndpointAddressException(error);

    /// <summary>
    /// 網址的主機是不是回送位址：<c>localhost</c>（不分大小寫）、<c>127.0.0.0/8</c>、<c>::1</c>，以及對應到 <c>127.0.0.0/8</c> 的 IPv6。
    /// 其他名稱（包含 <c>*.localhost</c> 與結尾有點的 <c>localhost.</c>）都不算，因為它們的解析不保證留在這台電腦。
    /// </summary>
    public static bool IsLoopbackHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        switch (uri.HostNameType)
        {
            case UriHostNameType.Dns:
            case UriHostNameType.Basic:
                return string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
            case UriHostNameType.IPv4:
            case UriHostNameType.IPv6:
                string host = uri.Host.TrimStart('[').TrimEnd(']');
                if (!IPAddress.TryParse(host, out IPAddress? address))
                {
                    return false;
                }

                if (address.IsIPv4MappedToIPv6)
                {
                    return IPAddress.IsLoopback(address.MapToIPv4());
                }

                return address.Equals(IPAddress.IPv6Loopback) || (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && IPAddress.IsLoopback(address));
            default:
                return false;
        }
    }

    /// <summary>網址的來源（與 <see cref="Origin"/> 相同的形式）；轉址的目標以它說明。</summary>
    public static string OriginOf(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string host = uri.HostNameType == UriHostNameType.Dns ? uri.IdnHost : uri.Host;
        string port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        return uri.Scheme + "://" + host + port;
    }

    public bool Equals(AiEndpointAddress? other) => other is not null && string.Equals(Normalized, other.Normalized, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as AiEndpointAddress);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Normalized);

    public override string ToString() => Normalized;
}

/// <summary>基底網址不被接受。訊息只說明原因，不含網址本身。</summary>
public sealed class AiEndpointAddressException : FormatException
{
    public AiEndpointAddressException(AiEndpointAddressError error)
        : base($"The endpoint base address is not accepted ({error}).")
    {
        Error = error;
    }

    /// <summary>原因。</summary>
    public AiEndpointAddressError Error { get; }
}
