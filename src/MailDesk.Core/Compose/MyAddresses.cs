using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>
/// 位址的等價形式：比較「是不是同一個人」時，不分大小寫，並忽略本機部分中第一個 <c>+</c> 之後的標記
/// （<c>a+news@example.com</c> 與 <c>A@example.com</c> 等價）。
/// </summary>
public static class AddressEquivalence
{
    /// <summary>
    /// 傳回位址的等價形式：去掉前後空白、轉為小寫，並去掉本機部分中第一個 <c>+</c> 到 <c>@</c> 之間的文字。
    /// 沒有 <c>@</c> 的文字只轉為小寫。
    /// </summary>
    public static string Normalize(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string lowered = address.Trim().ToLowerInvariant();
        int at = lowered.LastIndexOf('@');
        if (at <= 0)
        {
            return lowered;
        }

        int plus = lowered.IndexOf('+', 0, at);
        return plus < 0 ? lowered : string.Concat(lowered.AsSpan(0, plus), lowered.AsSpan(at));
    }

    /// <summary>兩個位址的等價形式相同。</summary>
    public static bool AreEquivalent(string first, string second) =>
        string.Equals(Normalize(first), Normalize(second), StringComparison.Ordinal);

    /// <summary>依等價形式去重，保留每個人第一次出現的位址與名稱，順序不變。</summary>
    public static IReadOnlyList<EmailAddress> Deduplicate(IEnumerable<EmailAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<EmailAddress> result = [];
        foreach (EmailAddress address in addresses)
        {
            if (seen.Add(Normalize(address.Address)))
            {
                result.Add(address);
            }
        }

        return result;
    }
}

/// <summary>
/// 我的位址：所有帳號的所有寄件身分的位址，以等價形式比較。回覆的收件者、全部回覆的副本與身分的選擇都依它判斷。
/// </summary>
public sealed class MyAddresses
{
    private readonly HashSet<string> _normalized;

    /// <summary>以位址清單建立；位址以等價形式保存。</summary>
    public MyAddresses(IEnumerable<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        _normalized = new HashSet<string>(addresses.Select(AddressEquivalence.Normalize), StringComparer.Ordinal);
    }

    /// <summary>沒有任何身分時的空集合。</summary>
    public static MyAddresses None { get; } = new([]);

    /// <summary>以所有帳號的所有身分建立。</summary>
    public static MyAddresses From(IEnumerable<SendingIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        return new MyAddresses(identities.Select(identity => identity.Address));
    }

    /// <summary>位址與某個身分的位址等價。</summary>
    public bool IsMe(string address) => _normalized.Contains(AddressEquivalence.Normalize(address));

    /// <summary>位址與某個身分的位址等價。</summary>
    public bool IsMe(EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IsMe(address.Address);
    }
}
