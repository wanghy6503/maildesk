using System.Text;

namespace MailDesk.Infrastructure.Mime;

/// <summary>
/// 來自郵件的協定值（字元集名稱、部分編號、傳輸編碼）寫入日誌與問題清單之前的處理：
/// 只保留可列印的 ASCII，其他字元換成問號，最多 40 個字元，讓惡意或損壞的值不能偽造日誌內容或灌爆日誌。
/// 這些值是協定資料，不是位址、主旨或內文。
/// </summary>
internal static class DiagnosticText
{
    private const int MaxLength = 40;

    public static string Of(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "(none)";
        }

        ReadOnlySpan<char> text = value.AsSpan().Trim();
        var builder = new StringBuilder(Math.Min(text.Length, MaxLength + 3));
        foreach (char c in text[..Math.Min(text.Length, MaxLength)])
        {
            builder.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        if (text.Length > MaxLength)
        {
            builder.Append("...");
        }

        return builder.ToString();
    }
}
