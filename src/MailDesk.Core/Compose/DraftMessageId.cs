using System.Globalization;

namespace MailDesk.Core.Compose;

/// <summary>以亂數填滿緩衝區；正式環境傳入密碼學等級的來源（例如 <c>RandomNumberGenerator.Fill</c>）。</summary>
public delegate void RandomFill(Span<byte> buffer);

/// <summary>草稿的 Message-ID：建立時產生一次，修訂之間不變，寄出時沿用。</summary>
public static class DraftMessageId
{
    /// <summary>亂數部分的字元數；每個字元 5 位元，共 130 位元。</summary>
    public const int RandomLength = 26;

    private const string Base32Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    /// <summary>
    /// 產生 <c>&lt;26 個小寫 base32 字元@網域&gt;</c>：網域取自 <paramref name="address"/> 最後一個 <c>@</c> 之後，
    /// 國際化網域轉為 ASCII 形式，並轉為小寫。郵件位址不會出現在 Message-ID 中，只有網域。
    /// </summary>
    /// <param name="address">身分的位址；草稿還沒有身分時用帳號的位址。</param>
    /// <param name="random">亂數來源。</param>
    /// <exception cref="ArgumentException">位址沒有網域，或網域無法轉為 ASCII 形式。</exception>
    public static string Create(string address, RandomFill random)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(random);
        return $"<{RandomPart(random)}@{AsciiDomainOf(address)}>";
    }

    /// <summary>
    /// 傳回 Message-ID 的網域部分（不含角括號，小寫）；不是 <c>&lt;…@…&gt;</c> 的形式時為 <see langword="null"/>。
    /// 凍結時以它判斷草稿建立後是否換了不同網域的身分。
    /// </summary>
    public static string? DomainOf(string messageId)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        string trimmed = messageId.Trim();
        int at = trimmed.LastIndexOf('@');
        if (trimmed.Length < 3 || trimmed[0] != '<' || trimmed[^1] != '>' || at <= 1 || at >= trimmed.Length - 2)
        {
            return null;
        }

        return trimmed[(at + 1)..^1].ToLowerInvariant();
    }

    /// <summary>位址網域的 ASCII 形式（小寫），與 <see cref="Create"/> 使用的相同。</summary>
    /// <exception cref="ArgumentException">位址沒有網域，或網域無法轉為 ASCII 形式。</exception>
    public static string AsciiDomainOf(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string trimmed = address.Trim();
        int at = trimmed.LastIndexOf('@');
        string domain = at < 0 ? string.Empty : trimmed[(at + 1)..];
        if (domain.Length == 0)
        {
            throw new ArgumentException("The address has no domain.", nameof(address));
        }

        return new IdnMapping { UseStd3AsciiRules = true }.GetAscii(domain).ToLowerInvariant();
    }

    private static string RandomPart(RandomFill random)
    {
        // 17 個位元組是 136 位元，取前 130 位元，每 5 位元對應一個字元
        Span<byte> bytes = stackalloc byte[17];
        random(bytes);
        Span<char> chars = stackalloc char[RandomLength];
        for (int index = 0; index < RandomLength; index++)
        {
            int bit = index * 5;
            int value = (bytes[bit / 8] << 8) | (bit / 8 + 1 < bytes.Length ? bytes[(bit / 8) + 1] : 0);
            chars[index] = Base32Alphabet[(value >> (11 - (bit % 8))) & 0x1F];
        }

        return new string(chars);
    }
}
