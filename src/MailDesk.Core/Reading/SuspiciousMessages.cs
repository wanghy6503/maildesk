using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reading;

/// <summary>一封郵件可疑的原因；討論串中的每封郵件各自檢查。</summary>
public enum SuspiciousReason
{
    /// <summary>回覆至的網域與寄件者的網域不同。</summary>
    ReplyToDomain,

    /// <summary>寄件者的顯示名稱中含有電子郵件位址，而它與實際的寄件者位址不同。</summary>
    DisplayNameAddress,

    /// <summary>寄件者的網域含有 punycode 標籤，或同一個標籤中混用拉丁字母與西里爾或希臘字母。</summary>
    SenderDomainScript,

    /// <summary>郵件中有文字看起來是網址、主機名稱卻與實際網址不同的連結。</summary>
    DeceptiveLinks,

    /// <summary>郵件有副本在垃圾郵件中。</summary>
    JunkPlacement,
}

/// <summary>檢查一封郵件需要的事實；全部來自郵件本身與本機，不對外查詢。</summary>
/// <param name="From">寄件者。</param>
/// <param name="ReplyTo">回覆至；沒有時是空的。</param>
/// <param name="HasJunkPlacement">郵件有副本在垃圾郵件中。</param>
/// <param name="DeceptiveLinkCount">內容管線算出的、文字與網址不符的連結數。</param>
public sealed record SuspiciousMessageFacts(
    EmailAddress From,
    IReadOnlyList<EmailAddress> ReplyTo,
    bool HasJunkPlacement,
    int DeceptiveLinkCount);

/// <summary>
/// 可疑郵件的檢查：只使用郵件本身與本機的資訊，不對外查詢。任何一項成立時卡片顯示警告色的行內通知並列出成立的原因。
/// </summary>
public static class SuspiciousMessages
{
    /// <summary>成立的原因，依固定的順序；都不成立時是空的。</summary>
    public static IReadOnlyList<SuspiciousReason> Check(SuspiciousMessageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var reasons = new List<SuspiciousReason>(5);
        string senderDomain = DomainOf(facts.From.Address);

        if (facts.ReplyTo.Count > 0 && senderDomain.Length > 0
            && facts.ReplyTo.Any(address => DomainOf(address.Address) is { Length: > 0 } other && !SameOrSubdomain(senderDomain, other)))
        {
            reasons.Add(SuspiciousReason.ReplyToDomain);
        }

        if (DisplayNameShowsAnotherAddress(facts.From))
        {
            reasons.Add(SuspiciousReason.DisplayNameAddress);
        }

        if (HasDeceptiveDomain(senderDomain))
        {
            reasons.Add(SuspiciousReason.SenderDomainScript);
        }

        if (facts.DeceptiveLinkCount > 0)
        {
            reasons.Add(SuspiciousReason.DeceptiveLinks);
        }

        if (facts.HasJunkPlacement)
        {
            reasons.Add(SuspiciousReason.JunkPlacement);
        }

        return reasons;
    }

    /// <summary>位址中 <c>@</c> 之後的網域（小寫、去掉結尾的點）；沒有時是空字串。</summary>
    public static string DomainOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return string.Empty;
        }

        int at = address.LastIndexOf('@');
        return at < 0 ? string.Empty : address[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>兩個網域相等，或其中一個是另一個的子網域。</summary>
    private static bool SameOrSubdomain(string first, string second) =>
        first == second
        || first.EndsWith("." + second, StringComparison.Ordinal)
        || second.EndsWith("." + first, StringComparison.Ordinal);

    /// <summary>顯示名稱中夾帶了一個與實際寄件者不同的位址。</summary>
    private static bool DisplayNameShowsAnotherAddress(EmailAddress from)
    {
        if (string.IsNullOrWhiteSpace(from.DisplayName))
        {
            return false;
        }

        string actual = from.Address.Trim().ToLowerInvariant();
        foreach (string token in from.DisplayName.Split([' ', '\t', '\n', '\r', '<', '>', '(', ')', '[', ']', ',', ';', '"', '\''], StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = token.Trim().TrimEnd('.', ':').ToLowerInvariant();
            int at = candidate.IndexOf('@', StringComparison.Ordinal);
            if (at > 0 && at < candidate.Length - 1 && candidate.LastIndexOf('@') == at && candidate[(at + 1)..].Contains('.', StringComparison.Ordinal) && candidate != actual)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>網域含有 punycode 標籤，或同一個標籤中混用拉丁字母與西里爾或希臘字母。</summary>
    private static bool HasDeceptiveDomain(string domain)
    {
        if (domain.Length == 0)
        {
            return false;
        }

        foreach (string label in domain.Split('.'))
        {
            if (label.StartsWith("xn--", StringComparison.Ordinal))
            {
                return true;
            }

            bool latin = false;
            bool confusable = false;
            foreach (char character in label)
            {
                if (!char.IsLetter(character))
                {
                    continue;
                }

                UnicodeScript script = ScriptOf(character);
                latin |= script == UnicodeScript.Latin;
                confusable |= script is UnicodeScript.Cyrillic or UnicodeScript.Greek;
            }

            if (latin && confusable)
            {
                return true;
            }
        }

        return false;
    }

    private static UnicodeScript ScriptOf(char character) => character switch
    {
        <= 'ɏ' => UnicodeScript.Latin,
        >= 'Ͱ' and <= 'Ͽ' => UnicodeScript.Greek,
        >= 'ἀ' and <= '῿' => UnicodeScript.Greek,
        >= 'Ѐ' and <= 'ӿ' => UnicodeScript.Cyrillic,
        >= 'Ԁ' and <= 'ԯ' => UnicodeScript.Cyrillic,
        _ => UnicodeScript.Other,
    };

    /// <summary>只分辨會互相混淆的三種文字；其他文字不在這條規則內。</summary>
    private enum UnicodeScript
    {
        Other,
        Latin,
        Greek,
        Cyrillic,
    }
}
