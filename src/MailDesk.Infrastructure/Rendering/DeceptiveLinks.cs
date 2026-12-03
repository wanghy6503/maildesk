using System.Buffers;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 文字與網址不符的連結：連結的文字看起來是網址，而它的主機名稱與實際網址的主機名稱不同
/// （去掉開頭的 <c>www.</c> 後不相等，實際網址的主機也不是文字中主機的子網域）。國際化網域一律以 punycode 比較。
/// </summary>
internal static partial class DeceptiveLinks
{
    // 看起來是網址的文字：可以有 http(s)://，主機至少兩段而且最後一段是字母，之後可以有連接埠與路徑
    [GeneratedRegex(@"^(?:https?://)?(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]*[\p{L}\p{N}])?\.)+\p{L}{2,}(?::\d{1,5})?(?:[/?#]\S*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UrlLikeText();

    // 比對看起來是網址的文字時，超過這個長度的不視為網址
    private const int MaxUrlLength = 2048;

    private static readonly SearchValues<char> WhitespaceCharacters = SearchValues.Create(" \t\r\n\f\v\u00A0\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000");

    /// <summary><paramref name="root"/> 之中文字與網址不符的 <c>http</c>、<c>https</c> 連結數。</summary>
    public static int Count(IElement root) =>
        MailHtml.Elements(root).Count(element =>
            element.Is("a")
            && element.GetAttribute("href") is { } href
            && Uri.TryCreate(href, UriKind.Absolute, out Uri? target)
            && (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps)
            && IsDeceptive(element.TextContent, target));

    /// <summary>連結文字 <paramref name="text"/> 看起來是網址，主機卻與 <paramref name="target"/> 的不同。</summary>
    public static bool IsDeceptive(string text, Uri target)
    {
        // 網址中不會有空白：文字去掉前後的空白之後還有空白的（「按這裡」這類一般的連結文字）不必再比對
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxUrlLength || trimmed.AsSpan().ContainsAny(WhitespaceCharacters) || !UrlLikeText().IsMatch(trimmed))
        {
            return false;
        }

        string withScheme = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "http://" + trimmed;
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out Uri? shown))
        {
            return false;
        }

        string shownHost = Host(shown);
        string actualHost = Host(target);
        return shownHost != actualHost && !actualHost.EndsWith("." + shownHost, StringComparison.Ordinal);
    }

    /// <summary>以 punycode 表示、小寫、去掉結尾的點與開頭的 <c>www.</c> 的主機名稱。</summary>
    private static string Host(Uri uri)
    {
        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
