namespace MailDesk.Core.Compose.Identities;

/// <summary>
/// 寄件身分的規則：欄位的正規化與檢查、版本是否加一、「我的位址」是否改變。只依輸入計算，不讀寫資料庫。
/// </summary>
public static class IdentityRules
{
    /// <summary>
    /// 正規化填寫的欄位：位址與顯示名稱去掉前後空白，回覆地址空白時為 <see langword="null"/>。
    /// </summary>
    public static IdentityEdit Normalize(IdentityEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        string? replyTo = string.IsNullOrWhiteSpace(edit.ReplyTo) ? null : edit.ReplyTo.Trim();
        return edit with { Address = (edit.Address ?? string.Empty).Trim(), DisplayName = (edit.DisplayName ?? string.Empty).Trim(), ReplyTo = replyTo };
    }

    /// <summary>
    /// 檢查新增或修改：位址合法、同一帳號內不分大小寫不重複；帳號身分的位址不能改變；回覆地址合法。
    /// 預設簽名是否存在由呼叫端檢查。
    /// </summary>
    /// <param name="edit">已經 <see cref="Normalize"/> 的欄位。</param>
    /// <param name="existing">同一個帳號目前所有的身分。</param>
    /// <param name="current">修改的身分；新增時為 <see langword="null"/>。</param>
    /// <returns>可以保存時是 <see cref="IdentityChangeStatus.Saved"/>，否則是第一個問題。</returns>
    public static IdentityChangeStatus Validate(IdentityEdit edit, IReadOnlyCollection<SendingIdentity> existing, SendingIdentity? current)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(existing);
        if (current is { IsAccountIdentity: true } && !string.Equals(current.Address, edit.Address, StringComparison.OrdinalIgnoreCase))
        {
            return IdentityChangeStatus.AccountAddressLocked;
        }

        if (!AddressValidation.IsValid(edit.Address))
        {
            return IdentityChangeStatus.InvalidAddress;
        }

        if (existing.Any(other => other.Id != current?.Id && string.Equals(other.Address, edit.Address, StringComparison.OrdinalIgnoreCase)))
        {
            return IdentityChangeStatus.DuplicateAddress;
        }

        if (edit.ReplyTo is { } replyTo && !AddressValidation.IsValid(replyTo))
        {
            return IdentityChangeStatus.InvalidReplyTo;
        }

        return IdentityChangeStatus.Saved;
    }

    /// <summary>位址、顯示名稱或回覆地址改變（寄出的 From 與 Reply-To 因此不同）時版本加一；只改預設簽名不加一。</summary>
    public static bool ChangesVersion(SendingIdentity current, IdentityEdit edit)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(edit);
        return !string.Equals(current.Address, edit.Address, StringComparison.Ordinal)
            || !string.Equals(current.DisplayName, edit.DisplayName, StringComparison.Ordinal)
            || !string.Equals(current.ReplyTo, edit.ReplyTo, StringComparison.Ordinal);
    }

    /// <summary>
    /// 位址的改變使「我的位址」不同：等價形式（不分大小寫、去掉本機部分的 <c>+</c> 標記）不同時才算，
    /// 只改大小寫不必重算討論串。
    /// </summary>
    public static bool ChangesMyAddresses(SendingIdentity current, IdentityEdit edit)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(edit);
        return !AddressEquivalence.AreEquivalent(current.Address, edit.Address);
    }
}
