using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結的種類。</summary>
public enum LinkKind
{
    /// <summary><c>http</c> 或 <c>https</c> 網址，可以交給系統瀏覽器開啟。</summary>
    Web,

    /// <summary><c>mailto:</c> 位址；撰寫郵件還沒有提供，只能複製位址。</summary>
    Mail,
}

/// <summary>
/// 一個可以進入確認的連結，以及確認畫面需要的事實。只有 <c>http</c>、<c>https</c> 與 <c>mailto</c> 三種協定可以建立；
/// 其他協定（<c>javascript:</c>、<c>file:</c>、任何應用程式的自訂協定）一律不能，郵件內容因此無法經由連結觸發其他程式。
/// </summary>
public sealed class LinkTarget
{
    private LinkTarget(LinkKind kind, string address, Uri? webAddress, string domain, string asciiDomain, string? mailAddress)
    {
        Kind = kind;
        Address = address;
        WebAddress = webAddress;
        Domain = domain;
        AsciiDomain = asciiDomain;
        MailAddress = mailAddress;
    }

    public LinkKind Kind { get; }

    /// <summary>實際的網址，原樣顯示給使用者（非 ASCII 的路徑與控制字元已以百分比編碼表示）。</summary>
    public string Address { get; }

    /// <summary><see cref="LinkKind.Web"/> 時要開啟的網址；<see cref="LinkKind.Mail"/> 時為 <see langword="null"/>。</summary>
    public Uri? WebAddress { get; }

    /// <summary>網域的 Unicode 形式（小寫，去掉結尾的點）；<see cref="LinkKind.Mail"/> 時為空字串。</summary>
    public string Domain { get; }

    /// <summary>網域實際的名稱（國際化網域為 punycode，小寫，去掉結尾的點）；「不再詢問」以它保存。</summary>
    public string AsciiDomain { get; }

    /// <summary>網域含有非 ASCII 字元，畫面要同時顯示 Unicode 與 punycode。</summary>
    public bool IsInternationalized => !string.Equals(Domain, AsciiDomain, StringComparison.Ordinal);

    /// <summary><see cref="LinkKind.Mail"/> 時的位址（已解碼，移除控制字元與雙向格式字元；多個位址以逗號分隔）。</summary>
    public string? MailAddress { get; }

    /// <summary>
    /// 依網址建立；協定不是 <c>http</c>、<c>https</c>、<c>mailto</c>，或網址無法解析時傳回 <see langword="false"/>。
    /// </summary>
    public static bool TryCreate(string address, [NotNullWhen(true)] out LinkTarget? target)
    {
        target = null;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        string trimmed = address.Trim();
        if (trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            // mailto 的位址清單不一定是合法的 URI 主機（例如逗號分隔的多個位址），所以不以 Uri 解析
            string recipients = trimmed["mailto:".Length..];
            int query = recipients.IndexOfAny(['?', '#']);
            string decoded = Clean(Uri.UnescapeDataString(query >= 0 ? recipients[..query] : recipients));
            if (decoded.Length == 0)
            {
                return false;
            }

            target = new LinkTarget(LinkKind.Mail, Clean(trimmed), null, string.Empty, string.Empty, decoded);
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.IdnHost.Length == 0)
        {
            return false;
        }

        string ascii = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        target = new LinkTarget(LinkKind.Web, uri.AbsoluteUri, uri, UnicodeOf(ascii), ascii, null);
        return true;
    }

    /// <summary>把 ASCII 網域轉成 Unicode 顯示；不是合法的 punycode 時原樣傳回。</summary>
    internal static string UnicodeOf(string asciiDomain)
    {
        try
        {
            return new IdnMapping().GetUnicode(asciiDomain).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return asciiDomain;
        }
    }

    /// <summary>移除控制字元與雙向格式字元：它們可以讓顯示的文字與實際的內容看起來不同。</summary>
    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsControl(character)
                || character is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString().Trim();
    }
}
