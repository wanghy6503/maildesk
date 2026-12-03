namespace MailDesk.Infrastructure.Storage.Recipients;

/// <summary>
/// 收件者歷史計算與排除的規則。位址一律先以 <see cref="Normalize"/> 轉為小寫再比對。
/// </summary>
public static class RecipientRules
{
    /// <summary>From、To、Cc 合計超過這個數目的郵件整封不計：通常是群發或郵件群組，收件者不是真正的往來對象。</summary>
    public const int MaxParticipants = 25;

    /// <summary>超過這個字元數的位址不記錄：多半是系統產生的追蹤位址。</summary>
    public const int MaxAddressLength = 40;

    /// <summary>本機部分在 <c>+</c> 之後至少有這麼多字元、而且含數字時，視為回覆權杖。</summary>
    public const int ReplyTokenMinLength = 8;

    /// <summary>
    /// 自動寄件者的本機部分前綴（小寫）。本機部分以其中任何一個開頭的位址不記錄，
    /// 例如 <c>noreply-billing</c>、<c>notifications</c>、<c>bounces+abc</c>。
    /// 只收錄明確表示「無人收信」或「系統產生」的名稱；<c>info</c>、<c>support</c> 這類有人回覆的角色位址仍然記錄。
    /// </summary>
    public static IReadOnlyList<string> AutomatedSenderPrefixes { get; } =
    [
        "noreply",
        "no-reply",
        "no_reply",
        "donotreply",
        "do-not-reply",
        "do_not_reply",
        "mailer-daemon",
        "postmaster",
        "bounce",
        "notification",
        "notify",
        "autoreply",
        "auto-reply",
        "auto_reply",
    ];

    /// <summary>位址比對用的形式：去掉前後空白後轉為小寫。</summary>
    public static string Normalize(string? address) => (address ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// 判斷一個位址是否不記錄。帳號本身的位址由呼叫端另外排除。
    /// </summary>
    /// <param name="normalizedAddress">以 <see cref="Normalize"/> 處理過的位址。</param>
    /// <param name="displayName">這個位址在郵件中的顯示名稱。</param>
    /// <returns>
    /// 下列任一成立時為 <see langword="true"/>：不是「本機部分@網域」的形式（例如未被解析的群組名稱）；
    /// 超過 <see cref="MaxAddressLength"/> 個字元；本機部分以 <see cref="AutomatedSenderPrefixes"/> 之一開頭；
    /// 顯示名稱含「 via 」（郵件群組代寄，不分大小寫）；本機部分在第一個 <c>+</c> 之後有
    /// <see cref="ReplyTokenMinLength"/> 個以上的字元而且含數字（回覆權杖）。
    /// </returns>
    public static bool IsExcluded(string normalizedAddress, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(normalizedAddress);
        int at = normalizedAddress.LastIndexOf('@');
        if (at <= 0 || at == normalizedAddress.Length - 1 || normalizedAddress.Length > MaxAddressLength)
        {
            return true;
        }

        string local = normalizedAddress[..at];
        foreach (string prefix in AutomatedSenderPrefixes)
        {
            if (local.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (displayName is not null && displayName.Contains(" via ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int plus = local.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            ReadOnlySpan<char> tag = local.AsSpan(plus + 1);
            if (tag.Length >= ReplyTokenMinLength && tag.IndexOfAnyInRange('0', '9') >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
