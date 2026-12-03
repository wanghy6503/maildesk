using System.Net;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>一個已下載的內文部分：內容類型、字元集與解除傳輸編碼後的位元組。</summary>
/// <param name="ContentType">內容類型，例如 <c>text/plain</c>、<c>text/html</c>。</param>
/// <param name="Charset">字元集名稱；沒有或無法辨識時以 UTF-8 解碼。</param>
/// <param name="Content">內容的位元組，未轉換字元集。</param>
public readonly record struct SearchBodyPart(string ContentType, string? Charset, ReadOnlyMemory<byte> Content);

/// <summary>
/// 一封郵件寫入全文索引的欄位，尚未經過索引的正規化（正規化由寫入時依索引分別進行）。
/// 增量維護與重建都以 <see cref="Create"/> 萃取，所以內文仍在本機時兩者的結果相同。
/// </summary>
/// <param name="Subject">主旨。</param>
/// <param name="Sender">From 的名稱與位址。</param>
/// <param name="Recipients">To、Cc、Bcc 的名稱與位址。</param>
/// <param name="Body">內文部分的文字，最多 <see cref="MaxBodyLength"/> 個字元；尚未下載時是空字串。</param>
/// <param name="Variants">保留給簡繁轉換的變體，目前一律是空字串。</param>
public sealed record SearchDocument(string Subject, string Sender, string Recipients, string Body, string Variants)
{
    /// <summary>內文最多索引的字元數。</summary>
    public const int MaxBodyLength = 15_000;

    /// <summary>不分隔文字的行內標記；其他標記（段落、表格儲存格、換行等）都視為一個空白，以免前後的字被接在一起。</summary>
    private static readonly HashSet<string> InlineTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdi", "bdo", "cite", "code", "data", "del", "dfn", "em", "font", "i", "ins", "kbd", "mark",
        "q", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "wbr",
    };

    /// <summary>
    /// 萃取一封郵件的索引欄位。內文是各內文部分依序解碼後的文字（HTML 去掉標記、指令碼與樣式並解碼字元參照），
    /// 連續的空白收斂成一個空白，合計最多 <see cref="MaxBodyLength"/> 個字元。
    /// </summary>
    /// <param name="subject">主旨。</param>
    /// <param name="addresses">郵件的位址。</param>
    /// <param name="bodyParts">已下載的內文部分，依部分編號排列；沒有時內文是空字串。</param>
    public static SearchDocument Create(string subject, MessageAddresses addresses, IEnumerable<SearchBodyPart> bodyParts)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(bodyParts);

        var body = new StringBuilder();
        foreach (SearchBodyPart part in bodyParts)
        {
            if (body.Length >= MaxBodyLength)
            {
                break;
            }

            string text = BodyText(part);
            if (text.Length == 0)
            {
                continue;
            }

            if (body.Length > 0)
            {
                body.Append(' ');
            }

            body.Append(text);
        }

        return new SearchDocument(
            subject,
            AddressText(addresses.From),
            AddressText([.. addresses.To, .. addresses.Cc, .. addresses.Bcc]),
            Truncate(body.ToString()),
            string.Empty);
    }

    /// <summary>一個內文部分的文字：依字元集解碼；HTML 去掉標記、指令碼與樣式並解碼字元參照；連續的空白收斂成一個空白。</summary>
    public static string BodyText(SearchBodyPart part)
    {
        ArgumentNullException.ThrowIfNull(part.ContentType);
        string text = Decode(part.Content.Span, part.Charset);
        if (IsHtml(part.ContentType))
        {
            text = HtmlToText(text);
        }

        return CollapseWhitespace(text);
    }

    private static string AddressText(IEnumerable<EmailAddress> addresses)
    {
        var builder = new StringBuilder();
        foreach (EmailAddress address in addresses)
        {
            Append(builder, address.DisplayName);
            Append(builder, address.Address);
        }

        return builder.ToString();

        static void Append(StringBuilder builder, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(value.Trim());
        }
    }

    private static bool IsHtml(string contentType) =>
        contentType.Trim().StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    /// <summary>以部分的字元集解碼；名稱無法辨識時以 UTF-8。開頭有位元組順序記號時以記號為準。</summary>
    private static string Decode(ReadOnlySpan<byte> content, string? charset)
    {
        Encoding encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim().Trim('"', '\''));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                encoding = Encoding.UTF8;
            }
        }

        foreach (Encoding marked in (ReadOnlySpan<Encoding>)[Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode])
        {
            ReadOnlySpan<byte> preamble = marked.Preamble;
            if (content.StartsWith(preamble))
            {
                return marked.GetString(content[preamble.Length..]);
            }
        }

        return encoding.GetString(content);
    }

    /// <summary>
    /// 去掉 HTML 的標記、註解、宣告、指令碼與樣式，再解碼字元參照。這不是完整的 HTML 剖析器：
    /// 只要讓可見的文字成為可搜尋的文字，格式錯誤的標記不擲出例外，盡量保留文字。
    /// </summary>
    private static string HtmlToText(string html)
    {
        var text = new StringBuilder(html.Length);
        int i = 0;
        while (i < html.Length)
        {
            char c = html[i];
            if (c != '<')
            {
                text.Append(c);
                i++;
                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }

            int nameStart = i + 1;
            bool closing = nameStart < html.Length && html[nameStart] == '/';
            if (closing)
            {
                nameStart++;
            }

            if (nameStart >= html.Length || !(char.IsAsciiLetter(html[nameStart]) || (!closing && html[nameStart] is '!' or '?')))
            {
                // 不是標記，例如「a < b」：保留小於符號
                text.Append(c);
                i++;
                continue;
            }

            int nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsAsciiLetterOrDigit(html[nameEnd]) || html[nameEnd] is '-' or ':'))
            {
                nameEnd++;
            }

            string name = html[nameStart..nameEnd];
            int tagEnd = TagEnd(html, nameEnd);
            if (!closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase)))
            {
                int close = html.IndexOf("</" + name, tagEnd, StringComparison.OrdinalIgnoreCase);
                tagEnd = close < 0 ? html.Length : TagEnd(html, close + 2 + name.Length);
            }

            if (!InlineTags.Contains(name))
            {
                text.Append(' ');
            }

            i = tagEnd;
        }

        return WebUtility.HtmlDecode(text.ToString());
    }

    /// <summary>
    /// 標記結束（<c>&gt;</c>）之後的位置；屬性值引號中的 <c>&gt;</c> 不算。引號只在等號之後才視為屬性值的開始，
    /// 所以未加引號的值中的撇號不會吞掉後面的文字。沒有結束時是文字的結尾。
    /// </summary>
    private static int TagEnd(string html, int start)
    {
        char quote = '\0';
        char previous = '\0';
        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'' && previous == '=')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }

            if (!char.IsWhiteSpace(c))
            {
                previous = c;
            }
        }

        return html.Length;
    }

    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string Truncate(string body)
    {
        if (body.Length <= MaxBodyLength)
        {
            return body;
        }

        // 不把代理字組從中間切開
        int length = char.IsHighSurrogate(body[MaxBodyLength - 1]) ? MaxBodyLength - 1 : MaxBodyLength;
        return body[..length];
    }
}
