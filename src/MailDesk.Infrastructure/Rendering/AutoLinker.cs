using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 自動連結：文字中的 <c>http://</c>、<c>https://</c> 網址、以 <c>www.</c> 開頭的網址（補上 <c>https://</c>）與電子郵件位址（成為 <c>mailto:</c>）。
/// 不處理連結與樣式中的文字、超過 <see cref="MaxTextLength"/> 字元的文字，也不自動連結其他協定。
/// 以逐字掃描找出候選，執行時間與文字長度成正比（不使用可能大量回溯的樣式比對）。
/// </summary>
internal static class AutoLinker
{
    /// <summary>超過這個長度的文字節點（純文字是一行）不自動連結。</summary>
    public const int MaxTextLength = 5000;

    /// <summary>自動連結 <paramref name="root"/> 之下所有文字節點（連結與樣式之中的除外）。</summary>
    public static void LinkTextNodes(IElement root)
    {
        IDocument document = root.Owner!;
        List<IText> texts = [.. MailHtml.Descendants(root).OfType<IText>().Where(text =>
            text.Data.Length <= MaxTextLength
            && MayContainLink(text.Data)
            && !MailHtml.IsInside(text, "a", root)
            && !MailHtml.IsInside(text, "style", root))];
        var edits = new List<(INode, INode[])>();
        foreach (IText text in texts)
        {
            List<INode> nodes = Linkify(document, text.Data);
            if (nodes.Count > 1 || nodes[0] is IElement)
            {
                edits.Add((text, [.. nodes]));
            }
        }

        DomEdit.Replace(edits);
    }

    /// <summary>把一段文字轉成文字節點與連結，依序加到 <paramref name="parent"/> 之後；文字過長時不自動連結。</summary>
    public static void AppendLinked(INode parent, string text)
    {
        IDocument document = parent.Owner!;
        if (text.Length > MaxTextLength || !MayContainLink(text))
        {
            parent.AppendChild(document.CreateTextNode(text));
            return;
        }

        foreach (INode node in Linkify(document, text))
        {
            parent.AppendChild(node);
        }
    }

    private static bool MayContainLink(string text) =>
        text.Contains("http", StringComparison.OrdinalIgnoreCase)
        || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
        || text.Contains('@', StringComparison.Ordinal);

    private static List<INode> Linkify(IDocument document, string text)
    {
        var nodes = new List<INode>();
        int position = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (FindLink(text, index, position) is not { } link)
            {
                continue;
            }

            if (link.Start > position)
            {
                nodes.Add(document.CreateTextNode(text[position..link.Start]));
            }

            IElement anchor = document.CreateElement("a");
            anchor.SetAttribute("href", link.Href);
            anchor.TextContent = text.Substring(link.Start, link.Length);
            nodes.Add(anchor);
            position = link.Start + link.Length;
            index = position - 1;
        }

        if (position < text.Length || nodes.Count == 0)
        {
            nodes.Add(document.CreateTextNode(text[position..]));
        }

        return nodes;
    }

    /// <summary>
    /// 在 <paramref name="index"/> 找到的連結：從這裡開始的網址，或這裡的「@」所在的電子郵件位址（不早於 <paramref name="floor"/>，即上一個連結的結尾）。
    /// </summary>
    private static (int Start, int Length, string Href)? FindLink(string text, int index, int floor)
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
        while (end < text.Length && !EndsUrl(text[end]))
        {
            end++;
        }

        string candidate = TrimTrailingPunctuation(text[index..end]);
        string href = c is 'w' or 'W' ? "https://" + candidate : candidate;
        bool valid = Uri.TryCreate(href, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Contains('.', StringComparison.Ordinal);
        return valid ? (index, candidate.Length, href) : null;
    }

    /// <summary>以 <paramref name="at"/> 的「@」為中心的電子郵件位址（只取 ASCII，網域至少兩段而且最後一段是兩個以上的字母）。</summary>
    private static (int Start, int Length, string Href)? Email(string text, int at, int floor)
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
        return (start, address.Length, "mailto:" + address);
    }

    private static readonly System.Buffers.SearchValues<char> AsciiLetters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    private static bool Starts(string text, int index, string prefix) =>
        string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>網址前面緊接著這些字元時不是網址的開頭（例如字的中間）。</summary>
    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '/' or '@';

    private static bool IsLocalPartCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '%' or '+' or '-';

    /// <summary>網址在空白、引號、角括號、控制字元與全形標點處結束。</summary>
    private static bool EndsUrl(char c) =>
        char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '\'' or '`'
        || c is >= (char)0x3000 and <= (char)0x303F
        || c is >= (char)0xFF01 and <= (char)0xFF0F
        || c is >= (char)0xFF1A and <= (char)0xFF20
        || c is >= (char)0xFF3B and <= (char)0xFF40
        || c is >= (char)0xFF5B and <= (char)0xFF65;

    /// <summary>去掉網址結尾的句讀；右括號只在網址中沒有對應的左括號時才去掉。</summary>
    private static string TrimTrailingPunctuation(string url)
    {
        int end = url.Length;
        while (end > 0)
        {
            char last = url[end - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"' or '*')
            {
                end--;
            }
            else if (last is ')' or ']' or '}' && Count(url, end, Opening(last)) < Count(url, end, last))
            {
                end--;
            }
            else
            {
                break;
            }
        }

        return url[..end];
    }

    private static char Opening(char closing) => closing switch
    {
        ')' => '(',
        ']' => '[',
        _ => '{',
    };

    private static int Count(string text, int end, char c) => text.AsSpan(0, end).Count(c);
}
