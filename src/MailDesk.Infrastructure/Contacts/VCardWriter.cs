using System.Text;
using MailDesk.Core.Contacts;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>
/// vCard 3.0 的輸出：UTF-8（不含 BOM）、CRLF 換行，文字依 RFC 2426 跳脫（<c>\\</c>、<c>\n</c>、<c>\,</c>、<c>\;</c>），
/// 每行超過 75 個位元組時折行（下一行以一個空白開頭），折行的位置不會切開一個字元的 UTF-8 位元組。
/// </summary>
/// <remarks>
/// 每張卡片有 <c>FN</c>（沒有名稱時是主要的位址）與 <c>N</c>（名稱放在名字的位置，3.0 規定一定要有），
/// 主要的位址在有多個位址時標示 <c>PREF</c>；公司、職稱、備註只在有值時輸出。<see cref="VCardReader"/> 讀回時得到相同的欄位。
/// </remarks>
public static class VCardWriter
{
    private const int MaxLineOctets = 75;

    /// <summary>依順序輸出每張卡片；欄位應是 <see cref="ContactFields.Normalize"/> 的形式而且至少有一個位址。</summary>
    public static byte[] Write(IEnumerable<ContactFields> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var builder = new StringBuilder();
        foreach (ContactFields card in cards)
        {
            Line(builder, "BEGIN:VCARD");
            Line(builder, "VERSION:3.0");
            string primary = card.EmailAddresses.Count > 0 ? card.EmailAddresses[0] : string.Empty;
            Line(builder, "FN:" + Escape(card.DisplayName.Length > 0 ? card.DisplayName : primary));
            Line(builder, "N:;" + Escape(card.DisplayName) + ";;;");
            for (int i = 0; i < card.EmailAddresses.Count; i++)
            {
                string type = i == 0 && card.EmailAddresses.Count > 1 ? "EMAIL;TYPE=INTERNET,PREF:" : "EMAIL;TYPE=INTERNET:";
                Line(builder, type + Escape(card.EmailAddresses[i]));
            }

            foreach (string phone in card.PhoneNumbers)
            {
                Line(builder, "TEL:" + Escape(phone));
            }

            Optional(builder, "ORG:", card.Company);
            Optional(builder, "TITLE:", card.JobTitle);
            Optional(builder, "NOTE:", card.Note);
            Line(builder, "END:VCARD");
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(builder.ToString());
    }

    private static void Optional(StringBuilder builder, string name, string value)
    {
        if (value.Length > 0)
        {
            Line(builder, name + Escape(value));
        }
    }

    private static string Escape(string value)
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

    /// <summary>寫入一行並在需要時折行：第一行最多 75 個位元組，之後每行是一個空白加上最多 74 個位元組。</summary>
    private static void Line(StringBuilder builder, string content)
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
}
