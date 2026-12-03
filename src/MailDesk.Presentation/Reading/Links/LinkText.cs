using System.Text.RegularExpressions;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>連結的文字與它實際前往的網址是否相符。</summary>
public static partial class LinkText
{
    /// <summary>
    /// 連結的文字看起來是網址（以 <c>http://</c>、<c>https://</c>、<c>www.</c> 開頭，或是網域的形式），
    /// 而它的主機名稱與實際的主機名稱不同時，傳回文字中的主機名稱（Unicode 形式）；相符或文字不像網址時傳回 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 兩邊都去掉開頭的 <c>www.</c> 再以 ASCII（punycode）形式比較；實際的主機是文字主機的子網域時視為相符
    /// （文字寫 <c>example.com</c>、實際前往 <c>mail.example.com</c>）。含有 <c>@</c> 或空白的文字不視為網址。
    /// </remarks>
    /// <param name="text">連結的文字；沒有時傳入 <see langword="null"/>。</param>
    /// <param name="asciiHost">實際網址的主機名稱（punycode，小寫）。</param>
    public static string? MismatchedHost(string? text, string asciiHost)
    {
        ArgumentNullException.ThrowIfNull(asciiHost);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string candidate = text.Trim().Trim('<', '>', '(', ')', '[', ']', '"', '\'', ',', ';');
        if (candidate.Length == 0 || candidate.Contains('@', StringComparison.Ordinal) || candidate.Any(char.IsWhiteSpace) || !LooksLikeAddress().IsMatch(candidate))
        {
            return null;
        }

        bool hasScheme = candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(hasScheme ? candidate : "http://" + candidate, UriKind.Absolute, out Uri? uri) || uri.IdnHost.Length == 0)
        {
            return null;
        }

        string textHost = WithoutWww(uri.IdnHost.TrimEnd('.').ToLowerInvariant());
        string actualHost = WithoutWww(asciiHost.TrimEnd('.').ToLowerInvariant());
        if (textHost == actualHost || actualHost.EndsWith("." + textHost, StringComparison.Ordinal))
        {
            return null;
        }

        return LinkTarget.UnicodeOf(uri.IdnHost.TrimEnd('.').ToLowerInvariant());
    }

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;

    /// <summary>以協定或 www. 開頭，或是「標籤.標籤…」而最後一個標籤至少兩個字母的網域，之後可以有連接埠與路徑。</summary>
    [GeneratedRegex(@"^(?:(?:https?://)\S+|www\.\S+|(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]*[\p{L}\p{N}])?\.)+\p{L}{2,}\.?(?::\d{1,5})?(?:[/?#]\S*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LooksLikeAddress();
}
