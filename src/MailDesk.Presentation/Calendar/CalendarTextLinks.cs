using System.Buffers;

namespace MailDesk.Presentation.Calendar;

/// <summary>純文字中的一段：一般的文字，或可以開啟的連結（<see cref="Address"/> 是要交給連結確認的網址）。</summary>
/// <param name="Text">顯示的文字。</param>
/// <param name="Address">連結的網址；一般的文字為 <see langword="null"/>。</param>
public sealed record CalendarTextSegment(string Text, string? Address)
{
    public bool IsLink => Address is not null;
}

/// <summary>
/// 事件的地點與描述是不可信的純文字：只找出其中的 <c>http://</c>、<c>https://</c> 網址、以 <c>www.</c> 開頭的網址（補上 <c>https://</c>）
/// 與電子郵件位址（成為 <c>mailto:</c>），其他一律是文字，不解讀任何標記。規則與郵件閱讀的自動連結相同：逐字掃描，
/// 時間與文字長度成正比；超過 5,000 字元的一行不找連結。
/// </summary>
public static class CalendarTextLinks
{
    /// <summary>超過這個長度的一行不找連結。</summary>
    public const int MaxLineLength = 5000;

    private static readonly SearchValues<char> AsciiLetters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>把文字切成一般的文字與連結，依原本的順序；串起來等於原文。</summary>
    public static IReadOnlyList<CalendarTextSegment> Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var segments = new List<CalendarTextSegment>();
        var plain = new System.Text.StringBuilder();
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline + 1;
            string line = text[lineStart..lineEnd];
            if (line.Length > MaxLineLength || !MayContainLink(line))
            {
                plain.Append(line);
            }
            else
            {
                AppendLinked(line, plain, segments);
            }

            if (newline < 0)
            {
                break;
            }

            lineStart = lineEnd;
        }

        Flush(plain, segments);
        return segments;
    }

    private static void AppendLinked(string line, System.Text.StringBuilder plain, List<CalendarTextSegment> segments)
    {
        int position = 0;
        for (int index = 0; index < line.Length; index++)
        {
            if (FindLink(line, index, position) is not { } link)
            {
                continue;
            }

            plain.Append(line, position, link.Start - position);
            Flush(plain, segments);
            segments.Add(new CalendarTextSegment(line.Substring(link.Start, link.Length), link.Href));
            position = link.Start + link.Length;
            index = position - 1;
        }

        plain.Append(line, position, line.Length - position);
    }

    private static void Flush(System.Text.StringBuilder plain, List<CalendarTextSegment> segments)
    {
        if (plain.Length > 0)
        {
            segments.Add(new CalendarTextSegment(plain.ToString(), null));
            plain.Clear();
        }
    }

    private static bool MayContainLink(string text) =>
        text.Contains("http", StringComparison.OrdinalIgnoreCase)
        || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
        || text.Contains('@', StringComparison.Ordinal);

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
