using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace MailDesk.Infrastructure.Storage.Content;

/// <summary>
/// 內容檔案的位址：內容的 SHA-256，以 64 個小寫十六進位字元表示。
/// 只能由驗證過的字串或計算出的雜湊建立，所以由它組成的路徑不可能含有分隔字元或 <c>..</c>。
/// </summary>
public readonly struct ContentHash : IEquatable<ContentHash>
{
    /// <summary>字串形式的長度。</summary>
    public const int Length = 64;

    /// <summary>雜湊與前置資料夾名稱唯一允許的字元。</summary>
    internal static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdef");

    private readonly string? _value;

    private ContentHash(string value)
    {
        _value = value;
    }

    /// <summary>64 個小寫十六進位字元。預設值沒有內容，取用時擲出例外，避免以空白的雜湊組出路徑。</summary>
    public string Value => _value ?? throw new InvalidOperationException("The content hash is uninitialized.");

    public static bool operator ==(ContentHash left, ContentHash right) => left.Equals(right);

    public static bool operator !=(ContentHash left, ContentHash right) => !left.Equals(right);

    /// <summary>驗證字串是 64 個小寫十六進位字元；大寫、長度不符或任何其他字元都不接受。</summary>
    public static bool TryParse([NotNullWhen(true)] string? value, out ContentHash hash)
    {
        if (value is { Length: Length } && !value.AsSpan().ContainsAnyExcept(HexDigits))
        {
            hash = new ContentHash(value);
            return true;
        }

        hash = default;
        return false;
    }

    /// <exception cref="FormatException">不是 64 個小寫十六進位字元。</exception>
    public static ContentHash Parse(string value) =>
        TryParse(value, out ContentHash hash) ? hash : throw new FormatException("A content hash must be 64 lowercase hexadecimal characters.");

    /// <summary>由 32 個位元組的 SHA-256 摘要建立。</summary>
    public static ContentHash FromSha256(ReadOnlySpan<byte> digest)
    {
        if (digest.Length != 32)
        {
            throw new ArgumentException("A SHA-256 digest is 32 bytes long.", nameof(digest));
        }

        return new ContentHash(Convert.ToHexStringLower(digest));
    }

    /// <summary>日誌只記錄前幾碼，足以對照問題又不洩漏完整的內容識別。</summary>
    public string ToShortString() => Value[..8];

    /// <summary>前 8 個位元組的數值；不同的雜湊可能相同，只用於可以容忍誤判的場合。</summary>
    internal ulong Prefix => ulong.Parse(Value.AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    public bool Equals(ContentHash other) => string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ContentHash other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    public override string ToString() => _value ?? string.Empty;
}
