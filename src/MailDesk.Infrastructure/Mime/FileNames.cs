using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace MailDesk.Infrastructure.Mime;

/// <summary>
/// 部分的檔名在寫入之前的整理。MailKit 解析 BODYSTRUCTURE 時已經合併 RFC 2231 的分段、依參數的字元集解碼，
/// 也解碼了參數值中的 RFC 2047 編碼字（常見的錯誤用法），這裡只處理它無法解碼時留下的原文。
/// </summary>
internal static class FileNames
{
    /// <summary>
    /// 整理檔名：RFC 2231 的字元集不認得時 MailKit 保留百分比編碼的原文，位元組是有效的 UTF-8 時以 UTF-8 解碼，
    /// 否則保留原文並標示為無法完全解碼；控制字元（展開折行後殘留的換行與定位字元）換成空白，去掉前後的空白。
    /// 路徑分隔字元等不適合作為本機檔名的字元不在這裡處理：檔名是郵件的資料，存檔時才依檔案系統的規則調整。
    /// </summary>
    /// <param name="fileName">BODYSTRUCTURE 的檔名。</param>
    /// <param name="undecoded">檔名中仍有無法解碼的部分。</param>
    /// <returns>整理後的檔名；沒有或只有空白時為 <see langword="null"/>。</returns>
    public static string? Clean(string? fileName, out bool undecoded)
    {
        undecoded = false;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string name = fileName;
        if (HasEncodedHighByte(name))
        {
            if (TryPercentDecodeUtf8(name, out string? decoded))
            {
                name = decoded;
            }
            else
            {
                undecoded = true;
            }
        }

        var builder = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        string cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>有 <c>%80</c> 到 <c>%FF</c> 的百分比編碼：ASCII 範圍以外的位元組，一般的檔名不會這樣寫。</summary>
    private static bool HasEncodedHighByte(string name)
    {
        for (int i = 0; i + 2 < name.Length; i++)
        {
            if (name[i] == '%' && name[i + 1] is (>= '8' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f') && char.IsAsciiHexDigit(name[i + 2]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryPercentDecodeUtf8(string name, [NotNullWhen(true)] out string? decoded)
    {
        decoded = null;
        var bytes = new List<byte>(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c > '\x7F')
            {
                return false;
            }

            if (c == '%' && i + 2 < name.Length && char.IsAsciiHexDigit(name[i + 1]) && char.IsAsciiHexDigit(name[i + 2]))
            {
                bytes.Add(byte.Parse(name.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                i += 2;
                continue;
            }

            bytes.Add((byte)c);
        }

        byte[] array = [.. bytes];
        if (!Utf8.IsValid(array))
        {
            return false;
        }

        decoded = Encoding.UTF8.GetString(array);
        return true;
    }
}
