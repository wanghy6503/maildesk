using System.Text;
using MailDesk.Infrastructure.Mime;

namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>
/// vCard 的語法層：檔案編碼的判斷、分行與折行、Quoted-Printable、結構化的值與跳脫、輸出的折行。
/// 匯入匯出的讀寫器與逐行模型共用，所以兩者對同一份檔案的解讀相同。
/// </summary>
internal static class VCardSyntax
{
    /// <summary>每個實體行最多的位元組數（不含行尾的 CRLF）。</summary>
    public const int MaxLineOctets = 75;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 依 BOM 或內容決定整個檔案的編碼：有 BOM 時依 BOM，否則是合法的 UTF-8 時是 UTF-8，不是時是 <paramref name="fallback"/>。
    /// UTF-16 的檔案先轉為 UTF-8 的位元組，之後一律以位元組處理。
    /// </summary>
    public static (byte[] Bytes, Encoding Encoding) Prepare(ReadOnlySpan<byte> content, Encoding fallback)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return (content[3..].ToArray(), Encoding.UTF8);
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            Encoding utf16 = content[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
            string text = MailCharsets.Lenient(utf16).GetString(content[2..]);
            return (Encoding.UTF8.GetBytes(text), Encoding.UTF8);
        }

        try
        {
            _ = StrictUtf8.GetCharCount(content);
            return (content.ToArray(), Encoding.UTF8);
        }
        catch (DecoderFallbackException)
        {
            return (content.ToArray(), fallback);
        }
    }

    /// <summary>
    /// 分行並接回折行，傳回每個邏輯行的位元組（不含行尾）；空行略過。Quoted-Printable 的值以行尾的 <c>=</c> 表示下一行是同一個值
    /// （2.1 的軟換行），這時整個下一行都接上；其他行以空白或 Tab 開頭時去掉那一個字元後接上。在位元組上接回，所以折行切開
    /// 多位元組字元也能還原。
    /// </summary>
    public static List<byte[]> LogicalLines(byte[] bytes)
    {
        var lines = new List<byte[]>();
        List<byte>? current = null;
        bool currentIsQuotedPrintable = false;
        int start = 0;
        while (start <= bytes.Length)
        {
            int end = Array.IndexOf(bytes, (byte)'\n', start);
            int next = end < 0 ? bytes.Length + 1 : end + 1;
            int length = (end < 0 ? bytes.Length : end) - start;
            if (length > 0 && bytes[start + length - 1] == '\r')
            {
                length--;
            }

            ReadOnlySpan<byte> physical = bytes.AsSpan(start, length);
            start = next;

            if (current is not null && currentIsQuotedPrintable && current.Count > 0 && current[^1] == '=')
            {
                current.RemoveAt(current.Count - 1);
                current.AddRange(physical);
                continue;
            }

            if (current is not null && physical.Length > 0 && physical[0] is (byte)' ' or (byte)'\t')
            {
                current.AddRange(physical[1..]);
                continue;
            }

            if (current is not null)
            {
                lines.Add([.. current]);
            }

            current = physical.Length == 0 ? null : [.. physical];
            currentIsQuotedPrintable = current is not null && IsQuotedPrintable(physical);
        }

        if (current is not null)
        {
            lines.Add([.. current]);
        }

        return lines;
    }

    /// <summary>名稱與參數之後的冒號（引號中的不算）的位置；沒有時為 -1。</summary>
    public static int HeaderEnd(ReadOnlySpan<byte> line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>以分隔字元切開，引號中的分隔字元不切；引號保留在各部分中。</summary>
    public static List<string> SplitOutsideQuotes(string text, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                current.Append(c);
            }
            else if (c == separator && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>Quoted-Printable 的解碼：<c>=XX</c> 是一個位元組，其他的 <c>=</c> 保留原樣。</summary>
    public static byte[] DecodeQuotedPrintable(ReadOnlySpan<byte> value)
    {
        var decoded = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '=' && i + 2 < value.Length && IsHex(value[i + 1]) && IsHex(value[i + 2]))
            {
                decoded.Add((byte)((HexValue(value[i + 1]) << 4) | HexValue(value[i + 2])));
                i += 2;
            }
            else
            {
                decoded.Add(value[i]);
            }
        }

        return [.. decoded];

        static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'F' or >= (byte)'a' and <= (byte)'f';

        static int HexValue(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;
    }

    /// <summary>以分隔字元切開結構化的值（前面是反斜線的分隔字元不切），各部分尚未解除跳脫。</summary>
    public static List<string> SplitStructured(string value, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                current.Append(value[i]).Append(value[i + 1]);
                i++;
            }
            else if (value[i] == separator)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(value[i]);
            }
        }

        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>3.0 與 4.0 的解除跳脫（<c>\\</c>、<c>\n</c>、<c>\,</c>、<c>\;</c>，其他字元前的反斜線去掉）；2.1 只把 <c>\;</c> 還原為分號。</summary>
    public static string Unescape(string value, bool escaped)
    {
        if (!escaped)
        {
            return value.Replace("\\;", ";", StringComparison.Ordinal);
        }

        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                result.Append(next switch
                {
                    'n' or 'N' => '\n',
                    _ => next,
                });
            }
            else
            {
                result.Append(value[i]);
            }
        }

        return result.ToString();
    }

    /// <summary>3.0 與 4.0 的文字跳脫：反斜線、換行、逗號、分號；歸位字元去掉。</summary>
    public static string Escape(string value)
    {
        var escaped = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    escaped.Append(@"\\");
                    break;
                case '\n':
                    escaped.Append(@"\n");
                    break;
                case '\r':
                    break;
                case ',':
                    escaped.Append(@"\,");
                    break;
                case ';':
                    escaped.Append(@"\;");
                    break;
                default:
                    escaped.Append(c);
                    break;
            }
        }

        return escaped.ToString();
    }

    /// <summary>
    /// 寫入一行並在需要時折行：第一行最多 75 個位元組，之後每行是一個空白加上最多 74 個位元組；不切開一個字元的 UTF-8 位元組，
    /// 以 CRLF 結尾。
    /// </summary>
    public static void AppendFolded(StringBuilder builder, string content)
    {
        int octets = 0;
        foreach (Rune rune in content.EnumerateRunes())
        {
            int length = rune.Utf8SequenceLength;
            if (octets + length > MaxLineOctets)
            {
                builder.Append("\r\n ");
                octets = 1;
            }

            builder.Append(rune);
            octets += length;
        }

        builder.Append("\r\n");
    }

    /// <summary>
    /// 寫入 Quoted-Printable 編碼的一行（只有 ASCII）：超過 75 個位元組時以軟換行（行尾的 <c>=</c>）折行，不切開 <c>=XX</c>，
    /// 名稱與參數留在第一行，以 CRLF 結尾。2.1 的讀取者以軟換行而不是行首的空白接回這種值。
    /// </summary>
    public static void AppendQuotedPrintableFolded(StringBuilder builder, string content, int valueStart)
    {
        int lineStart = 0;
        while (content.Length - lineStart > MaxLineOctets)
        {
            // 每行最多 74 個字元加上軟換行的等號；名稱與參數不折開，=XX 也不折開
            int split = Math.Max(lineStart + MaxLineOctets - 1, valueStart);
            while (split > Math.Max(lineStart, valueStart) && (content[split - 1] == '=' || (split - 2 >= lineStart && content[split - 2] == '=')))
            {
                split--;
            }

            if (split <= lineStart || split >= content.Length)
            {
                break;
            }

            builder.Append(content, lineStart, split - lineStart).Append("=\r\n");
            lineStart = split;
        }

        builder.Append(content, lineStart, content.Length - lineStart).Append("\r\n");
    }

    private static bool IsQuotedPrintable(ReadOnlySpan<byte> line)
    {
        int colon = HeaderEnd(line);
        string header = Encoding.Latin1.GetString(colon < 0 ? line : line[..colon]);
        return header.Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
    }
}
