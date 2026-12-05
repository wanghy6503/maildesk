using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>新草稿的寄件身分。所有方法都只依參數判斷，不依焦點或最近使用的帳號猜測。</summary>
public static class IdentitySelection
{
    /// <summary>
    /// 回覆與轉寄的身分（帳號固定是來源的帳號）。依序檢查來源的收件者與副本中的每個位址：
    /// 位址（不分大小寫）與名稱都等於某個別名身分時立即採用它；只有其中一項相等時記為候選並繼續；
    /// 檢查完有候選時採用第一個候選；否則以等價形式比較位址，等於某個別名身分時採用它；否則採用帳號身分。
    /// 名稱的比較只在兩邊都有名稱時成立（去掉前後空白後逐字相等），沒有名稱的收件者不會因此符合沒有名稱的身分。
    /// </summary>
    /// <param name="source">來源郵件。</param>
    /// <param name="identities">身分；可以包含其他帳號的身分，只考慮來源帳號的。</param>
    /// <returns>採用的身分；來源帳號沒有任何身分時為 <see langword="null"/>。</returns>
    public static SendingIdentity? ForReplyOrForward(SourceMessage source, IEnumerable<SendingIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(identities);
        List<SendingIdentity> ofAccount = [.. Ordered(identities.Where(identity => identity.Account == source.Account))];
        List<SendingIdentity> aliases = [.. ofAccount.Where(identity => !identity.IsAccountIdentity)];
        List<EmailAddress> recipients = [.. source.To, .. source.Cc];

        SendingIdentity? candidate = null;
        foreach (EmailAddress recipient in recipients)
        {
            foreach (SendingIdentity alias in aliases)
            {
                bool addressMatches = string.Equals(alias.Address.Trim(), recipient.Address.Trim(), StringComparison.OrdinalIgnoreCase);
                bool nameMatches = NamesMatch(alias.DisplayName, recipient.DisplayName);
                if (addressMatches && nameMatches)
                {
                    return alias;
                }

                if ((addressMatches || nameMatches) && candidate is null)
                {
                    candidate = alias;
                }
            }
        }

        if (candidate is not null)
        {
            return candidate;
        }

        foreach (EmailAddress recipient in recipients)
        {
            SendingIdentity? equivalent = aliases.FirstOrDefault(alias => AddressEquivalence.AreEquivalent(alias.Address, recipient.Address));
            if (equivalent is not null)
            {
                return equivalent;
            }
        }

        return ofAccount.FirstOrDefault(identity => identity.IsAccountIdentity);
    }

    /// <summary>
    /// 再次寄送的身分：來源帳號中位址等於來源寄件者的身分（先不分大小寫逐字比較，再以等價形式比較），沒有時用帳號身分。
    /// </summary>
    /// <returns>採用的身分；來源帳號沒有任何身分時為 <see langword="null"/>。</returns>
    public static SendingIdentity? ForResend(SourceMessage source, IEnumerable<SendingIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(identities);
        List<SendingIdentity> ofAccount = [.. Ordered(identities.Where(identity => identity.Account == source.Account))];
        if (source.From is { } from)
        {
            SendingIdentity? match =
                ofAccount.FirstOrDefault(identity => string.Equals(identity.Address.Trim(), from.Address.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? ofAccount.FirstOrDefault(identity => AddressEquivalence.AreEquivalent(identity.Address, from.Address));
            if (match is not null)
            {
                return match;
            }
        }

        return ofAccount.FirstOrDefault(identity => identity.IsAccountIdentity);
    }

    /// <summary>
    /// 新信的身分：目前的檢視只屬於一個帳號時為該帳號的帳號身分；否則只有一個帳號時為它的帳號身分；
    /// 否則為設定的預設寄件身分（仍存在時）；都沒有時為 <see langword="null"/>，寄送前必須由使用者選擇。
    /// </summary>
    /// <param name="identities">所有可用帳號的所有身分；帳號的數目以其中不同的帳號計算。</param>
    /// <param name="viewAccount">目前的檢視只屬於一個帳號時是那個帳號；跨帳號的檢視為 <see langword="null"/>。</param>
    /// <param name="defaultIdentity">設定的預設寄件身分；沒有設定時為 <see langword="null"/>。</param>
    public static SendingIdentity? ForNewMessage(IEnumerable<SendingIdentity> identities, AccountId? viewAccount, IdentityId? defaultIdentity)
    {
        ArgumentNullException.ThrowIfNull(identities);
        List<SendingIdentity> all = [.. identities];
        if (viewAccount is { } account
            && all.FirstOrDefault(identity => identity.Account == account && identity.IsAccountIdentity) is { } ofView)
        {
            return ofView;
        }

        List<AccountId> accounts = [.. all.Select(identity => identity.Account).Distinct()];
        if (accounts.Count == 1 && all.FirstOrDefault(identity => identity.IsAccountIdentity) is { } only)
        {
            return only;
        }

        return defaultIdentity is { } id ? all.FirstOrDefault(identity => identity.Id == id) : null;
    }

    private static IEnumerable<SendingIdentity> Ordered(IEnumerable<SendingIdentity> identities) =>
        identities.OrderBy(identity => identity.SortOrder).ThenBy(identity => identity.Id.Value);

    private static bool NamesMatch(string identityName, string? recipientName)
    {
        string left = identityName.Trim();
        string right = recipientName?.Trim() ?? string.Empty;
        return left.Length > 0 && string.Equals(left, right, StringComparison.Ordinal);
    }
}
