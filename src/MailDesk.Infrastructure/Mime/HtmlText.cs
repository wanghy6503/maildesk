using System.Net;
using System.Text;

namespace MailDesk.Infrastructure.Mime;

/// <summary>HTML 內文轉成可讀的純文字，供摘要使用。</summary>
public static class HtmlText
{
    /// <summary>不分隔文字的行內標記；其他標記（段落、表格儲存格、換行等）都視為一個空白，以免前後的字被接在一起。</summary>
    private static readonly HashSet<string> InlineTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdi", "bdo", "cite", "code", "data", "del", "dfn", "em", "font", "i", "ins", "kbd", "mark",
        "q", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "wbr",
    };

    /// <summary>內容不是可見文字的元素：整個元素連同內容一起去掉。</summary>
    private static readonly HashSet<string> HiddenContentTags = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "title" };

    /// <summary>
    /// 去掉 HTML 的標記、註解、宣告、指令碼、樣式與文件標題，再解碼字元參照。
    /// 這不是完整的 HTML 剖析器：只要讓可見的文字成為可讀的文字，格式錯誤的標記不擲出例外，盡量保留文字。
    /// 空白不在這裡合併。
    /// </summary>
    public static string ToPlainText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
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
            if (!closing && HiddenContentTags.Contains(name))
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
}
