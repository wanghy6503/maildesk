using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>收件者欄位中的一個位址標記。</summary>
/// <param name="DisplayName">名稱（外層的引號已去掉）；沒有時為 <see langword="null"/>。</param>
/// <param name="Address">
/// 位址；無法解析的片段是去掉前後空白的原文，讓使用者看得到並修改它，而不是被默默丟棄。
/// </param>
/// <param name="IsValid">位址的格式合法（<see cref="AddressValidation.IsValid"/>），而且片段的結構可以解析。</param>
public sealed record AddressToken(string? DisplayName, string Address, bool IsValid)
{
    /// <summary>轉為草稿保存的位址；不合法的標記也保存原文，寄送前的檢查會再判斷一次。</summary>
    public EmailAddress ToEmailAddress() => new(DisplayName, Address);
}

/// <summary>把輸入或貼上的文字拆成位址標記。</summary>
public static class AddressParser
{
    /// <summary>
    /// 解析一段文字。辨識 <c>位址</c>、<c>名稱 &lt;位址&gt;</c>、<c>"名稱" &lt;位址&gt;</c> 與 <c>位址 (名稱)</c>，
    /// 以 <c>,</c>、<c>;</c> 與換行分隔（引號、角括號與括號內的分隔字元不算）。空白的片段略過；
    /// 無法解析的片段成為一個不合法的標記。
    /// </summary>
    public static IReadOnlyList<AddressToken> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<AddressToken> tokens = [];
        foreach (string fragment in Split(text))
        {
            string trimmed = fragment.Trim();
            if (trimmed.Length > 0)
            {
                tokens.Add(ParseFragment(trimmed));
            }
        }

        return tokens;
    }

    private static List<string> Split(string text)
    {
        List<string> fragments = [];
        StringBuilder current = new();
        bool quoted = false;
        int angle = 0;
        int paren = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (quoted)
            {
                if (c == '\\' && index + 1 < text.Length)
                {
                    current.Append(c).Append(text[++index]);
                    continue;
                }

                if (c == '"')
                {
                    quoted = false;
                }
                else if (c is '\r' or '\n')
                {
                    // 換行一律是分隔字元：沒有關上的引號不能把下一行的位址吞掉
                    quoted = false;
                    fragments.Add(current.ToString());
                    current.Clear();
                    continue;
                }

                current.Append(c);
                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    break;
                case '<':
                    angle++;
                    break;
                case '>' when angle > 0:
                    angle--;
                    break;
                case '(':
                    paren++;
                    break;
                case ')' when paren > 0:
                    paren--;
                    break;
                case '\r' or '\n':
                    angle = 0;
                    paren = 0;
                    fragments.Add(current.ToString());
                    current.Clear();
                    continue;
                case ',' or ';' when angle == 0 && paren == 0:
                    fragments.Add(current.ToString());
                    current.Clear();
                    continue;
            }

            current.Append(c);
        }

        fragments.Add(current.ToString());
        return fragments;
    }

    private static AddressToken ParseFragment(string fragment)
    {
        int open = fragment.LastIndexOf('<');
        if (open >= 0)
        {
            int close = fragment.IndexOf('>', open);
            if (close != fragment.Length - 1 || fragment.IndexOf('<') != open)
            {
                return Invalid(fragment);
            }

            string address = fragment[(open + 1)..close].Trim();
            if (address.Length == 0 || HasUnclosedQuote(fragment[..open]))
            {
                return Invalid(fragment);
            }

            return new AddressToken(CleanName(fragment[..open]), address, AddressValidation.IsValid(address));
        }

        if (fragment.Contains('>', StringComparison.Ordinal))
        {
            return Invalid(fragment);
        }

        if (fragment.EndsWith(')') && !fragment.StartsWith('"'))
        {
            int start = fragment.IndexOf('(', StringComparison.Ordinal);
            if (start <= 0)
            {
                return Invalid(fragment);
            }

            string address = fragment[..start].Trim();
            string? name = CleanName(fragment[(start + 1)..^1]);
            return new AddressToken(name, address, AddressValidation.IsValid(address));
        }

        return new AddressToken(null, fragment, AddressValidation.IsValid(fragment));
    }

    private static string? CleanName(string raw)
    {
        string name = raw.Trim();
        if (name.Length >= 2 && name[0] == '"' && name[^1] == '"')
        {
            name = name[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal).Trim();
        }

        return name.Length == 0 ? null : name;
    }

    private static bool HasUnclosedQuote(string text)
    {
        bool quoted = false;
        for (int index = 0; index < text.Length; index++)
        {
            if (quoted && text[index] == '\\')
            {
                index++;
            }
            else if (text[index] == '"')
            {
                quoted = !quoted;
            }
        }

        return quoted;
    }

    private static AddressToken Invalid(string fragment) => new(null, fragment, false);
}

/// <summary>位址格式的判斷（只看格式，不查詢網域是否存在）。</summary>
public static class AddressValidation
{
    private const string AtomSpecials = "!#$%&'*+-/=?^_`{|}~";

    /// <summary>
    /// 位址的格式合法：只有一個分隔本機部分與網域的 <c>@</c>（引號字串中的不算）；本機部分是 dot-atom
    /// 或引號字串（都可以有非 ASCII 字元）；網域至少兩段，每段是字母、數字與連字號（不在開頭或結尾），
    /// 或可以轉為 ASCII 形式的國際化網域；任何位置都不接受空白與角括號。
    /// </summary>
    public static bool IsValid(string address)
    {
        if (string.IsNullOrEmpty(address)
            || address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>'))
        {
            return false;
        }

        int at = address.LastIndexOf('@');
        if (at <= 0 || at == address.Length - 1)
        {
            return false;
        }

        return IsValidLocalPart(address[..at]) && IsValidDomain(address[(at + 1)..]);
    }

    /// <summary>
    /// 本機部分（最後一個 <c>@</c> 之前）全是 ASCII 字元。不是的位址需要 SMTPUTF8，MailDesk 不支援寄出。
    /// 沒有 <c>@</c> 時檢查整段文字。
    /// </summary>
    public static bool HasAsciiLocalPart(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        int at = address.LastIndexOf('@');
        string local = at < 0 ? address : address[..at];
        return local.All(char.IsAscii);
    }

    private static bool IsValidLocalPart(string local)
    {
        if (local[0] == '"')
        {
            return IsValidQuotedString(local);
        }

        string[] atoms = local.Split('.');
        return atoms.All(atom => atom.Length > 0 && atom.All(IsAtomChar));
    }

    private static bool IsValidQuotedString(string local)
    {
        if (local.Length < 2 || local[^1] != '"')
        {
            return false;
        }

        for (int index = 1; index < local.Length - 1; index++)
        {
            char c = local[index];
            if (c == '\\')
            {
                // 跳脫的字元不能是結尾的引號本身
                if (++index >= local.Length - 1)
                {
                    return false;
                }
            }
            else if (c == '"')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAtomChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || AtomSpecials.Contains(c, StringComparison.Ordinal) || !char.IsAscii(c);

    private static bool IsValidDomain(string domain)
    {
        string ascii = domain;
        if (!domain.All(char.IsAscii))
        {
            try
            {
                ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(domain);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        string[] labels = ascii.Split('.');
        return labels.Length >= 2 && labels.All(IsValidLabel);
    }

    private static bool IsValidLabel(string label) =>
        label.Length is > 0 and <= 63
        && label[0] != '-'
        && label[^1] != '-'
        && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
