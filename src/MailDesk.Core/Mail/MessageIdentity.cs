using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MailDesk.Core.Mail;

/// <summary>
/// 判斷兩份副本是不是同一封郵件的識別鍵，以及 Message-ID 的正規化。
/// </summary>
public static class MessageIdentity
{
    /// <summary>
    /// 去掉前後空白與一對角括號（括號內側的空白也去掉）。沒有值時是空字串。
    /// 不改變大小寫：Message-ID 的比較區分大小寫。
    /// </summary>
    public static string NormalizeMessageId(string? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        ReadOnlySpan<char> text = value.AsSpan().Trim();
        if (text.Length >= 2 && text[0] == '<' && text[^1] == '>')
        {
            text = text[1..^1].Trim();
        }

        return text.ToString();
    }

    /// <summary>
    /// 計算識別鍵。使用標籤的帳號有提供者的郵件識別（Gmail 的 X-GM-MSGID）時是 <c>gm:</c> 加上它；
    /// 其他情形是 <c>h:</c> 加上標頭摘要的 SHA-256 前 16 個位元組（小寫十六進位）。
    /// </summary>
    /// <remarks>
    /// 摘要由下列各項以換行字元串接後以 UTF-8 編碼：正規化的 Message-ID；Date 標頭的 Unix 秒（沒有時為空字串，
    /// 不以伺服器的接收時間代替，因為同一封郵件在不同資料夾的接收時間不同）；去掉前後空白的主旨；
    /// From 的位址轉小寫、排序後以逗號串接；To 與 Cc 的位址合併、轉小寫、去重、排序後以逗號串接。
    /// 不含 Bcc：寄件備份中的副本可能帶有 Bcc，收件者收到的沒有。
    /// 沒有 Message-ID 也沒有 Date、而主旨與位址都相同的兩封郵件會被視為同一封，這是已知且接受的限制。
    /// </remarks>
    /// <param name="usesLabels">帳號使用標籤。</param>
    /// <param name="providerMessageId">提供者的郵件識別（十進位字串）；沒有時為 <see langword="null"/>。</param>
    /// <param name="messageId">Message-ID 標頭。</param>
    /// <param name="date">Date 標頭；沒有或無法解析時為 <see langword="null"/>。</param>
    /// <param name="subject">解碼後的主旨。</param>
    /// <param name="from">From 的位址。</param>
    /// <param name="to">To 的位址。</param>
    /// <param name="cc">Cc 的位址。</param>
    public static string ComputeKey(
        bool usesLabels,
        string? providerMessageId,
        string? messageId,
        DateTimeOffset? date,
        string? subject,
        IEnumerable<string> from,
        IEnumerable<string> to,
        IEnumerable<string> cc)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(cc);

        if (usesLabels && !string.IsNullOrWhiteSpace(providerMessageId))
        {
            return "gm:" + providerMessageId.Trim();
        }

        string text = string.Join(
            '\n',
            NormalizeMessageId(messageId),
            date is { } value ? value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : string.Empty,
            (subject ?? string.Empty).Trim(),
            JoinAddresses(from, distinct: false),
            JoinAddresses(to.Concat(cc), distinct: true));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return "h:" + Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }

    private static string JoinAddresses(IEnumerable<string> addresses, bool distinct)
    {
        IEnumerable<string> lowered = addresses.Select(a => a.ToLowerInvariant());
        if (distinct)
        {
            lowered = lowered.Distinct(StringComparer.Ordinal);
        }

        return string.Join(',', lowered.Order(StringComparer.Ordinal));
    }
}
