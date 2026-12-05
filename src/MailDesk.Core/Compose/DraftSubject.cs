using System.Text.RegularExpressions;

namespace MailDesk.Core.Compose;

/// <summary>回覆與轉寄的主旨：去掉既有的回覆與轉寄前綴，再加上固定、不在地化的 <c>Re:</c> 或 <c>Fwd:</c>。</summary>
public static partial class DraftSubject
{
    /// <summary>回覆加上的前綴。</summary>
    public const string ReplyPrefix = "Re:";

    /// <summary>轉寄加上的前綴。</summary>
    public const string ForwardPrefix = "Fwd:";

    /// <summary>回覆與全部回覆的主旨。</summary>
    public static string ForReply(string subject) => WithPrefix(subject, ReplyPrefix);

    /// <summary>轉寄與以附件轉寄的主旨。</summary>
    public static string ForForward(string subject) => WithPrefix(subject, ForwardPrefix);

    /// <summary>
    /// 重複去掉主旨開頭可辨識的前綴，傳回剩下的主旨（去掉開頭的空白）。可辨識的前綴是常見語言的回覆與轉寄字詞
    /// （不分大小寫）後接半形或全形冒號，前後可以有空白；字詞後面沒有冒號時不是前綴。
    /// </summary>
    public static string StripPrefixes(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        string rest = subject;
        while (true)
        {
            Match match = Prefix().Match(rest);
            if (!match.Success)
            {
                return rest.TrimStart();
            }

            rest = rest[match.Length..];
        }
    }

    /// <summary>去掉既有的前綴後加上 <paramref name="prefix"/> 與一個空白；剩下的主旨是空的時只有前綴本身。</summary>
    public static string WithPrefix(string subject, string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        string rest = StripPrefixes(subject);
        return rest.Length == 0 ? prefix : $"{prefix} {rest}";
    }

    // 字詞依序是 Re、Fw、Fwd、Aw、Wg、Sv、Vs、Tr、Rv、Antw，以及中文的回覆、回复、答复、轉寄、转发、轉送、轉發；
    // 冒號是半形或全形。中文以跳脫序列表示，因為產品程式碼的字串常值不放中日韓文字
    [GeneratedRegex(
        "^\\s*(?:re|fwd|fw|aw|wg|sv|vs|tr|rv|antw|\u56DE\u8986|\u56DE\u590D|\u7B54\u590D|\u8F49\u5BC4|\u8F6C\u53D1|\u8F49\u9001|\u8F49\u767C)\\s*[:\uFF1A]\\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();
}
