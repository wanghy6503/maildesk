using System.Buffers;

namespace MailDesk.Core.Conversion;

/// <summary>文字中的一個網址或電子郵件位址。</summary>
/// <param name="Start">在原文中的起點（UTF-16 索引）。</param>
/// <param name="Length">原文中的長度。</param>
/// <param name="Href">連結的目標：網址本身（<c>www.</c> 開頭的補上 <c>https://</c>），或 <c>mailto:</c> 加位址。</param>
public readonly record struct TextLink(int Start, int Length, string Href);

/// <summary>
/// 找出文字中的網址與電子郵件位址，規則與閱讀區的自動連結相同：<c>http://</c>、<c>https://</c> 與 <c>www.</c> 開頭的網址
/// （前面緊接字母、數字或 <c>.-_/@</c> 時不算開頭；在空白、引號、角括號、控制字元與全形標點處結束，去掉結尾的句讀，
/// 右括號只在沒有對應的左括號時去掉；主機名稱必須含點），以及 ASCII 的電子郵件位址（網域至少兩段、最後一段是兩個以上的字母）。
/// </summary>
/// <remarks>
/// 以逐字掃描找出候選，執行時間與文字長度成正比。緊接在中文字之後的網址（例如「访问https://…」）因為前一個字是字母，
/// 與閱讀區一樣不算網址。
/// </remarks>
public static class TextLinkDetector
{
    private static readonly SearchValues<char> AsciiLetters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>依出現順序列出 <paramref name="text"/> 中互不重疊的網址與電子郵件位址。</summary>
    public static IReadOnlyList<TextLink> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!MayContainLink(text))
        {
            return [];
        }

        var links = new List<TextLink>();
        int floor = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (FindAt(text, index, floor) is not { } link)
            {
                continue;
            }

            links.Add(link);
            floor = link.Start + link.Length;
            index = floor - 1;
        }

        return links;
    }

    private static bool MayContainLink(string text) =>
        text.Contains("http", StringComparison.OrdinalIgnoreCase)
        || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
        || text.Contains('@', StringComparison.Ordinal);

    /// <summary>在 <paramref name="index"/> 開始的網址，或這裡的「@」所在的電子郵件位址（不早於 <paramref name="floor"/>，即上一個連結的結尾）。</summary>
    private static TextLink? FindAt(string text, int index, int floor)
    {
        char c = text[index];
        if (c == '@')
        {
            return Email(text, index, floor);
        }

        bool startsUrl = (c is 'h' or 'H' && (Starts(text, index, "http://") || Starts(text, index, "https://")))
            || (c is 'w' or 'W' && Starts(text, index, "www."));
        if (!startsUrl || (index > 0 && IsWordCharacter(text[index - 1])))
        {
            return null;
        }

        int end = index;
        while (end < text.Length && !TextBoundaries.EndsToken(text[end]))
        {
            end++;
        }

        string candidate = TextBoundaries.TrimTrailingPunctuation(text[index..end]);
        string href = c is 'w' or 'W' ? "https://" + candidate : candidate;
        bool valid = Uri.TryCreate(href, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Contains('.', StringComparison.Ordinal);
        return valid ? new TextLink(index, candidate.Length, href) : null;
    }

    /// <summary>以 <paramref name="at"/> 的「@」為中心的電子郵件位址（只取 ASCII，網域至少兩段而且最後一段是兩個以上的字母）。</summary>
    private static TextLink? Email(string text, int at, int floor)
    {
        int start = at;
        while (start > floor && IsLocalPartCharacter(text[start - 1]))
        {
            start--;
        }

        while (start < at && !char.IsAsciiLetterOrDigit(text[start]))
        {
            start++;
        }

        int end = at + 1;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '.' or '-'))
        {
            end++;
        }

        while (end > at + 1 && text[end - 1] is '.' or '-')
        {
            end--;
        }

        if (start == at || end == at + 1 || !char.IsAsciiLetterOrDigit(text[at + 1]))
        {
            return null;
        }

        ReadOnlySpan<char> domain = text.AsSpan(at + 1, end - at - 1);
        int lastDot = domain.LastIndexOf('.');
        if (lastDot < 0 || domain.Length - lastDot - 1 < 2 || domain[(lastDot + 1)..].ContainsAnyExcept(AsciiLetters))
        {
            return null;
        }

        string address = text[start..end];
        return new TextLink(start, address.Length, "mailto:" + address);
    }

    private static bool Starts(string text, int index, string prefix) =>
        string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>網址前面緊接著這些字元時不是網址的開頭（例如字的中間）。</summary>
    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '/' or '@';

    private static bool IsLocalPartCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '%' or '+' or '-';
}
