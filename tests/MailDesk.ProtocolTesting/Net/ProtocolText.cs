using System.Globalization;
using System.Text;

namespace MailDesk.ProtocolTesting.Net;

/// <summary>
/// 協定行與文字之間的轉換，以及 IMAP literal 標記的辨識。
/// </summary>
internal static class ProtocolText
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>把一行協定資料解碼成不含行尾的文字。</summary>
    public static string Decode(byte[] line)
    {
        int length = line.Length;
        if (length > 0 && line[length - 1] == '\n')
        {
            length--;
            if (length > 0 && line[length - 1] == '\r')
            {
                length--;
            }
        }

        return Utf8.GetString(line, 0, length);
    }

    /// <summary>把文字編碼成以 CRLF 結尾的一行。</summary>
    public static byte[] EncodeLine(string text) => Utf8.GetBytes(text + "\r\n");

    public static byte[] Encode(string text) => Utf8.GetBytes(text);

    /// <summary>
    /// 判斷一行是否以 literal 標記結尾（<c>{n}</c>、用戶端的 <c>{n+}</c>，以及 <c>~{n}</c> 形式的二進位 literal），
    /// 若是則取得 literal 的長度。
    /// </summary>
    public static bool TryGetLiteralLength(string text, out long length) =>
        TryGetLiteralLength(text, out length, out _);

    /// <summary>同上，並指出是否為同步 literal（<c>{n}</c>，用戶端必須等伺服器回覆「+」才送出內容）。</summary>
    public static bool TryGetLiteralLength(string text, out long length, out bool synchronizing)
    {
        length = 0;
        synchronizing = false;
        if (!text.EndsWith('}'))
        {
            return false;
        }

        int open = text.LastIndexOf('{');
        if (open < 0)
        {
            return false;
        }

        ReadOnlySpan<char> digits = text.AsSpan(open + 1, text.Length - open - 2);
        synchronizing = !digits.EndsWith("+");
        if (!synchronizing)
        {
            digits = digits[..^1];
        }

        if (digits.IsEmpty)
        {
            return false;
        }

        foreach (char c in digits)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out length);
    }
}
