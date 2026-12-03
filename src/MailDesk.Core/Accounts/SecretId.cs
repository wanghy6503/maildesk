using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace MailDesk.Core.Accounts;

/// <summary>
/// 機密的參照：隨機產生的不透明識別碼，固定是 32 個小寫十六進位字元。
/// 機密檔案的路徑只由通過驗證的識別碼組成，參照被竄改成路徑片段（例如含有 <c>..</c> 或分隔字元）時一律被拒絕。
/// 識別碼本身不是機密，可以存在帳號設定中；日誌只記錄前幾碼。
/// </summary>
/// <remarks>預設值不是合法的識別碼，只能由 <see cref="New"/> 或剖析取得。</remarks>
public readonly record struct SecretId
{
    private const int Length = 32;

    /// <summary>日誌中代表一個機密時使用的字元數；足以分辨同一個設定檔中的機密，又不寫出完整的參照。</summary>
    private const int LogPrefixLength = 6;

    private readonly string? _value;

    private SecretId(string value)
    {
        _value = value;
    }

    /// <summary>識別碼的文字。</summary>
    /// <exception cref="InvalidOperationException">這是未經產生或剖析的預設值。</exception>
    public string Value => _value ?? throw new InvalidOperationException("The secret identifier has not been initialised.");

    /// <summary>寫入日誌用的前幾碼。</summary>
    public string LogPrefix => Value[..LogPrefixLength];

    /// <summary>以密碼學安全的亂數產生新的識別碼。</summary>
    public static SecretId New() => new(RandomNumberGenerator.GetHexString(Length, lowercase: true));

    /// <summary>剖析識別碼；只接受 32 個小寫十六進位字元，不去除空白、不轉換大小寫。</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out SecretId id)
    {
        if (text is { Length: Length } && text.All(IsLowerHexDigit))
        {
            id = new SecretId(text);
            return true;
        }

        id = default;
        return false;
    }

    /// <exception cref="FormatException"><paramref name="text"/> 不是合法的識別碼。</exception>
    public static SecretId Parse(string text) =>
        TryParse(text, out SecretId id) ? id : throw new FormatException("The text is not a secret identifier.");

    public override string ToString() => _value ?? string.Empty;

    private static bool IsLowerHexDigit(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f');
}
