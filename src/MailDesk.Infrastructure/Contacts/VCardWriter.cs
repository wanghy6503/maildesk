using System.Text;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.VCard;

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
    /// <summary>依順序輸出每張卡片；欄位應是 <see cref="ContactFields.Normalize"/> 的形式而且至少有一個位址。</summary>
    public static byte[] Write(IEnumerable<ContactFields> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var builder = new StringBuilder();
        foreach (ContactFields card in cards)
        {
            VCardSyntax.AppendFolded(builder, "BEGIN:VCARD");
            VCardSyntax.AppendFolded(builder, "VERSION:3.0");
            string primary = card.EmailAddresses.Count > 0 ? card.EmailAddresses[0] : string.Empty;
            VCardSyntax.AppendFolded(builder, "FN:" + VCardSyntax.Escape(card.DisplayName.Length > 0 ? card.DisplayName : primary));
            VCardSyntax.AppendFolded(builder, "N:;" + VCardSyntax.Escape(card.DisplayName) + ";;;");
            for (int i = 0; i < card.EmailAddresses.Count; i++)
            {
                string type = i == 0 && card.EmailAddresses.Count > 1 ? "EMAIL;TYPE=INTERNET,PREF:" : "EMAIL;TYPE=INTERNET:";
                VCardSyntax.AppendFolded(builder, type + VCardSyntax.Escape(card.EmailAddresses[i]));
            }

            foreach (string phone in card.PhoneNumbers)
            {
                VCardSyntax.AppendFolded(builder, "TEL:" + VCardSyntax.Escape(phone));
            }

            Optional(builder, "ORG:", card.Company);
            Optional(builder, "TITLE:", card.JobTitle);
            Optional(builder, "NOTE:", card.Note);
            VCardSyntax.AppendFolded(builder, "END:VCARD");
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(builder.ToString());
    }

    private static void Optional(StringBuilder builder, string name, string value)
    {
        if (value.Length > 0)
        {
            VCardSyntax.AppendFolded(builder, name + VCardSyntax.Escape(value));
        }
    }
}
