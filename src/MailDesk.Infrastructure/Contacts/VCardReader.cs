using System.Globalization;
using System.Text;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Mime;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>
/// vCard 的讀取：取出每張卡片的基本欄位（<c>FN</c>、<c>N</c>、<c>EMAIL</c>、<c>TEL</c>、<c>ORG</c>、<c>TITLE</c>、<c>NOTE</c>），其他屬性略過。
/// </summary>
/// <remarks>
/// <para>
/// 接受 3.0 與 4.0，也接受常見的 2.1 寫法：以 CRLF 或 LF 分行；以空白或 Tab 開頭的行接在前一行之後（折行）；
/// Quoted-Printable 的值以行尾的 <c>=</c> 接續下一行；屬性名稱前的群組（<c>item1.EMAIL</c>）去掉；參數可以加引號；
/// 2.1 不帶名稱的參數（<c>INTERNET</c>、<c>QUOTED-PRINTABLE</c>、<c>PREF</c>）也認得。
/// </para>
/// <para>
/// 檔案以位元組處理，每個值依它的 <c>CHARSET</c> 參數解碼，沒有時依整個檔案的編碼：有 BOM 時依 BOM，否則是合法的 UTF-8 時是 UTF-8，
/// 不是時是呼叫端指定的備用編碼。無法解碼的位元組成為 U+FFFD，不擲出例外。3.0 與 4.0 的值依 RFC 解除跳脫
/// （<c>\\</c>、<c>\n</c>、<c>\,</c>、<c>\;</c>）；2.1 沒有跳脫，只在結構化的值中以 <c>\;</c> 表示分號。
/// </para>
/// <para>
/// 電子郵件位址依偏好排列：有 <c>PREF</c> 參數（4.0 的數字越小越優先）或 <c>TYPE=PREF</c> 的在前，其餘依檔案中的順序。
/// 沒有 <c>FN</c> 時名稱由 <c>N</c> 組成；<c>FN</c> 只是其中一個位址而 <c>N</c> 是空的（沒有名稱的聯絡人匯出的形式）時，名稱是空的。
/// 讀取不檢查位址的格式，由呼叫端決定如何處理。
/// </para>
/// </remarks>
public static class VCardReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>讀出檔案中的每張卡片，依檔案中的順序；欄位是 <see cref="ContactFields.Normalize"/> 的形式。</summary>
    /// <param name="content">檔案的內容。</param>
    /// <param name="fallback">檔案沒有 BOM、又不是合法的 UTF-8 時使用的編碼。</param>
    public static IReadOnlyList<ContactFields> Read(ReadOnlySpan<byte> content, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        (byte[] bytes, Encoding fileEncoding) = Prepare(content, fallback);
        var cards = new List<ContactFields>();
        CardBuilder? card = null;
        int nested = 0;
        foreach (byte[] line in LogicalLines(bytes))
        {
            if (Parse(line) is not { } property)
            {
                continue;
            }

            if (property.Name == "BEGIN" && IsVCard(property))
            {
                if (card is null)
                {
                    card = new CardBuilder();
                }
                else
                {
                    nested++;
                }

                continue;
            }

            if (property.Name == "END" && IsVCard(property))
            {
                if (nested > 0)
                {
                    nested--;
                }
                else if (card is not null)
                {
                    cards.Add(card.Build());
                    card = null;
                }

                continue;
            }

            if (card is not null && nested == 0)
            {
                card.Add(property, fileEncoding);
            }
        }

        // 檔案結尾少了 END:VCARD 時，已讀到的內容仍然是一張卡片
        if (card is not null)
        {
            cards.Add(card.Build());
        }

        return cards;
    }

    /// <summary>依 BOM 或內容決定整個檔案的編碼；UTF-16 的檔案先轉為 UTF-8 的位元組，之後一律以位元組處理。</summary>
    private static (byte[] Bytes, Encoding Encoding) Prepare(ReadOnlySpan<byte> content, Encoding fallback)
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
    /// 分行並接回折行。Quoted-Printable 的值以行尾的 <c>=</c> 表示下一行是同一個值（2.1 的軟換行），這時整個下一行都接上；
    /// 其他行以空白或 Tab 開頭時去掉那一個字元後接上。
    /// </summary>
    private static List<byte[]> LogicalLines(byte[] bytes)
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

    private static bool IsQuotedPrintable(ReadOnlySpan<byte> line)
    {
        int colon = HeaderEnd(line);
        string header = Encoding.Latin1.GetString(colon < 0 ? line : line[..colon]);
        return header.Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>名稱與參數之後的冒號（引號中的不算）的位置；沒有時為 -1。</summary>
    private static int HeaderEnd(ReadOnlySpan<byte> line)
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

    private static Property? Parse(byte[] line)
    {
        int colon = HeaderEnd(line);
        if (colon <= 0)
        {
            return null;
        }

        // 名稱與參數只有 ASCII；Latin-1 逐位元組對應，不會因為不認得的位元組失敗
        string header = Encoding.Latin1.GetString(line, 0, colon);
        List<string> parts = SplitOutsideQuotes(header, ';');
        string name = parts[0].Trim();
        int dot = name.LastIndexOf('.');
        if (dot >= 0)
        {
            name = name[(dot + 1)..];
        }

        var parameters = new Parameters();
        foreach (string part in parts.Skip(1))
        {
            parameters.Add(part);
        }

        return new Property(name.ToUpperInvariant(), parameters, line[(colon + 1)..]);
    }

    private static bool IsVCard(Property property) =>
        Encoding.Latin1.GetString(property.Value).Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase);

    private static List<string> SplitOutsideQuotes(string text, char separator)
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
    private static byte[] DecodeQuotedPrintable(byte[] value)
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
    private static List<string> SplitStructured(string value, char separator)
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

    /// <summary>3.0 與 4.0 的解除跳脫；2.1 只把 <c>\;</c> 還原為分號。</summary>
    private static string Unescape(string value, bool escaped)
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

    private sealed record Property(string Name, Parameters Parameters, byte[] Value);

    /// <summary>一個屬性的參數：類型、編碼、字元集、偏好與值的型別。</summary>
    private sealed class Parameters
    {
        public HashSet<string> Types { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Encoding { get; private set; }

        public string? Charset { get; private set; }

        public int? Preference { get; private set; }

        public string? ValueType { get; private set; }

        public void Add(string parameter)
        {
            int equals = parameter.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                AddBare(parameter.Trim());
                return;
            }

            string key = parameter[..equals].Trim().ToUpperInvariant();
            string value = parameter[(equals + 1)..].Trim();
            switch (key)
            {
                case "TYPE":
                    foreach (string type in SplitOutsideQuotes(value, ','))
                    {
                        foreach (string inner in Unquote(type).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            AddType(inner);
                        }
                    }

                    break;
                case "ENCODING":
                    Encoding = Unquote(value);
                    break;
                case "CHARSET":
                    Charset = Unquote(value);
                    break;
                case "PREF":
                    if (int.TryParse(Unquote(value), NumberStyles.None, CultureInfo.InvariantCulture, out int preference))
                    {
                        Preference = Math.Min(Preference ?? int.MaxValue, preference);
                    }

                    break;
                case "VALUE":
                    ValueType = Unquote(value);
                    break;
            }
        }

        public bool IsQuotedPrintable => string.Equals(Encoding, "QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);

        public bool IsBinary => Encoding is not null && (Encoding.Equals("B", StringComparison.OrdinalIgnoreCase) || Encoding.Equals("BASE64", StringComparison.OrdinalIgnoreCase));

        private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;

        private void AddBare(string value)
        {
            if (value.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) || value.Equals("BASE64", StringComparison.OrdinalIgnoreCase)
                || value.Equals("8BIT", StringComparison.OrdinalIgnoreCase) || value.Equals("7BIT", StringComparison.OrdinalIgnoreCase))
            {
                Encoding = value;
            }
            else if (value.Length > 0)
            {
                AddType(value);
            }
        }

        private void AddType(string type)
        {
            if (type.Equals("PREF", StringComparison.OrdinalIgnoreCase))
            {
                Preference = Math.Min(Preference ?? int.MaxValue, 1);
            }

            Types.Add(type);
        }
    }

    /// <summary>收集一張卡片的屬性；版本可能出現在任何位置，所以到卡片結束時才解讀值。</summary>
    private sealed class CardBuilder
    {
        private readonly List<(Property Property, string Text)> _properties = [];
        private bool _escaped = true;

        public void Add(Property property, Encoding fileEncoding)
        {
            if (property.Parameters.IsBinary)
            {
                return;
            }

            byte[] raw = property.Parameters.IsQuotedPrintable ? DecodeQuotedPrintable(property.Value) : property.Value;
            Encoding encoding = property.Parameters.Charset is { } declared && MailCharsets.TryResolve(declared, out Encoding? resolved)
                ? resolved
                : fileEncoding;
            string text = MailCharsets.Lenient(encoding).GetString(raw);
            if (property.Name == "VERSION")
            {
                _escaped = text.Trim() != "2.1";
                return;
            }

            _properties.Add((property, text));
        }

        public ContactFields Build()
        {
            string formatted = string.Empty;
            List<string> name = [];
            var emails = new List<(string Address, int Preference, int Order)>();
            var phones = new List<string>();
            string company = string.Empty;
            string title = string.Empty;
            var notes = new List<string>();
            foreach ((Property property, string text) in _properties)
            {
                switch (property.Name)
                {
                    case "FN" when formatted.Length == 0:
                        formatted = Unescape(text, _escaped).Trim();
                        break;
                    case "N" when name.Count == 0:
                        name = [.. SplitStructured(text, ';').Select(part => Unescape(part, _escaped).Trim())];
                        break;
                    case "EMAIL":
                        string address = Unescape(text, _escaped).Trim();
                        if (address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                        {
                            address = address["mailto:".Length..];
                        }

                        emails.Add((address, property.Parameters.Preference ?? int.MaxValue, emails.Count));
                        break;
                    case "TEL":
                        string phone = Unescape(text, _escaped).Trim();
                        if (phone.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
                        {
                            phone = phone["tel:".Length..];
                        }

                        phones.Add(phone);
                        break;
                    case "ORG" when company.Length == 0:
                        company = string.Join(", ", SplitStructured(text, ';').Select(part => Unescape(part, _escaped).Trim()).Where(part => part.Length > 0));
                        break;
                    case "TITLE" when title.Length == 0:
                        title = Unescape(text, _escaped).Trim();
                        break;
                    case "NOTE":
                        notes.Add(Unescape(text, _escaped));
                        break;
                }
            }

            List<string> addresses = [.. emails.OrderBy(email => email.Preference).ThenBy(email => email.Order).Select(email => email.Address)];
            string structured = ComposeName(name);
            string displayName = formatted.Length == 0 ? structured
                : structured.Length == 0 && addresses.Any(address => string.Equals(address, formatted, StringComparison.OrdinalIgnoreCase)) ? string.Empty
                : formatted;
            return new ContactFields
            {
                DisplayName = displayName,
                EmailAddresses = addresses,
                PhoneNumbers = phones,
                Company = company,
                JobTitle = title,
                Note = string.Join("\n", notes),
            }.Normalize();
        }

        /// <summary>
        /// 以 <c>N</c> 的姓、名組成名稱：兩者都含中日韓字元時姓在前、不加空白（「王小明」），否則名在前、以空白分隔。
        /// 稱謂、中間名與後綴不放進名稱。
        /// </summary>
        private static string ComposeName(List<string> name)
        {
            string family = name.Count > 0 ? name[0] : string.Empty;
            string given = name.Count > 1 ? name[1] : string.Empty;
            if (family.Length > 0 && given.Length > 0 && IsCjk(family) && IsCjk(given))
            {
                return family + given;
            }

            return string.Join(' ', new[] { given, family }.Where(part => part.Length > 0));
        }

        /// <summary>含平假名、片假名、中日韓統一表意文字（含擴充）、韓文音節或相容表意文字。</summary>
        private static bool IsCjk(string text)
        {
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (rune.Value is (>= 0x3040 and <= 0x30FF)
                    or (>= 0x3400 and <= 0x9FFF)
                    or (>= 0xAC00 and <= 0xD7AF)
                    or (>= 0xF900 and <= 0xFAFF)
                    or (>= 0x20000 and <= 0x3FFFF))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
