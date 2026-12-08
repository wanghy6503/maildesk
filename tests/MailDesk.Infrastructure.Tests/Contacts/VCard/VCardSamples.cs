using System.Text;
using MailDesk.Infrastructure.Contacts.VCard;

namespace MailDesk.Infrastructure.Tests.Contacts.VCard;

/// <summary>vCard 測試共用的卡片與輔助方法。</summary>
internal static class VCardSamples
{
    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Apple 通訊錄寫法的 3.0 卡片：群組前綴與 X-ABLabel、重複的 TYPE、內嵌相片、分類與不認得的屬性。</summary>
    public const string Apple30 =
        "BEGIN:VCARD\r\n" +
        "VERSION:3.0\r\n" +
        "PRODID:-//Apple Inc.//iPhone OS 17.0//EN\r\n" +
        "N:王;小明;;;\r\n" +
        "FN:王小明\r\n" +
        "NICKNAME:阿明\r\n" +
        "ORG:範例公司;研發部\r\n" +
        "TITLE:資深工程師\r\n" +
        "item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.com\r\n" +
        "item1.X-ABLabel:_$!<Work>!$_\r\n" +
        "EMAIL;type=INTERNET;type=HOME:wang@example.org\r\n" +
        "TEL;type=CELL;type=VOICE;type=pref:+886 912 345 678\r\n" +
        "TEL;type=WORK;type=VOICE;X-CUSTOM=keep:02-2345-6789\r\n" +
        "item2.ADR;type=HOME;type=pref:;;信義路一段 1 號\\n5 樓;台北市;;100;台灣\r\n" +
        "item2.X-ABADR:tw\r\n" +
        "item3.ADR;type=WORK:;;1 Main St;Springfield;IL;62701;USA\r\n" +
        "item3.X-ABLabel:辦公室\r\n" +
        "item4.URL;type=pref:https://example.com/ming\r\n" +
        "item4.X-ABLabel:_$!<HomePage>!$_\r\n" +
        "BDAY;value=date:1985-04-12\r\n" +
        "NOTE:第一行\\n第二行，含逗號\\, 與分號\\;\r\n" +
        "PHOTO;ENCODING=b;TYPE=JPEG:/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/\r\n" +
        "CATEGORIES:朋友,同事\r\n" +
        "X-SOCIALPROFILE;type=twitter;x-user=ming:https://example.com/ming\r\n" +
        "X-ACTIVITY-ALERT:type=text\\,sound=<none>\r\n" +
        "REV:2026-12-01T08:00:00Z\r\n" +
        "UID:4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C\r\n" +
        "END:VCARD\r\n";

    /// <summary>4.0 的卡片：PREF 參數、引號中的類型、tel: 網址、LABEL、沒有年份的生日、網址形式的相片、不認得的參數。</summary>
    public const string Modern40 =
        "BEGIN:VCARD\r\n" +
        "VERSION:4.0\r\n" +
        "UID:urn:uuid:5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c\r\n" +
        "FN:Amy Chen\r\n" +
        "N:Chen;Amy;Lee;Dr.;PhD\r\n" +
        "EMAIL;TYPE=work:amy@example.com\r\n" +
        "EMAIL;TYPE=home;PREF=1:amy.chen@example.net\r\n" +
        "TEL;VALUE=uri;TYPE=\"voice,cell\":tel:+1-202-555-0100\r\n" +
        "TEL;TYPE=fax:+1-202-555-0199\r\n" +
        "ADR;TYPE=work;LABEL=\"1 Main St\\nSpringfield\":;;1 Main St;Springfield;IL;62701;USA\r\n" +
        "URL:https://example.org/amy\r\n" +
        "ORG:Contoso;Sales;West\r\n" +
        "TITLE:Manager\r\n" +
        "BDAY:--0229\r\n" +
        "NOTE:Likes\\, a lot\r\n" +
        "PHOTO:https://example.com/amy.jpg\r\n" +
        "X-UNKNOWN;X-PARAM=1:value\r\n" +
        "END:VCARD\r\n";

    /// <summary>只有必要屬性的 4.0 卡片。</summary>
    public const string Minimal40 =
        "BEGIN:VCARD\r\n" +
        "VERSION:4.0\r\n" +
        "UID:urn:uuid:0e2a4c6e-8a0c-4e2a-9c4e-6a8c0e2a4c6e\r\n" +
        "FN:Bob\r\n" +
        "END:VCARD\r\n";

    static VCardSamples() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Big5 => Encoding.GetEncoding(950);

    public static VCardDocument Parse(string vcard)
    {
        VCardParseResult result = VCardDocument.Parse(vcard);
        Assert.True(result.Succeeded, $"Parse failed: {result.Error}");
        return result.Document;
    }

    public static VCardDocument Parse(byte[] content, Encoding fallback)
    {
        VCardParseResult result = VCardDocument.Parse(content, fallback);
        Assert.True(result.Succeeded, $"Parse failed: {result.Error}");
        return result.Document;
    }

    /// <summary>輸出後再解析一次。</summary>
    public static VCardDocument Reparse(VCardDocument document) => Parse(document.ToBytes(), Big5);

    public static string[] Lines(VCardDocument document) => [.. document.Properties.Select(property => property.Line)];

    /// <summary>兩份卡片的屬性清單的差異（多重集合）：只在前者的行與只在後者的行，各依出現的順序。</summary>
    public static (string[] Removed, string[] Added) Diff(VCardDocument before, VCardDocument after)
    {
        List<string> removed = [.. Lines(before)];
        var added = new List<string>();
        foreach (string line in Lines(after))
        {
            if (!removed.Remove(line))
            {
                added.Add(line);
            }
        }

        return ([.. removed], [.. added]);
    }

    /// <summary>兩份卡片的屬性清單只差 <paramref name="removed"/> 與 <paramref name="added"/> 這些行。</summary>
    public static void AssertDiff(VCardDocument before, VCardDocument after, string[] removed, string[] added)
    {
        (string[] actualRemoved, string[] actualAdded) = Diff(before, after);
        Assert.Equal(removed, actualRemoved);
        Assert.Equal(added, actualAdded);
    }

    public static string QuotedPrintable(byte[] bytes) => string.Concat(bytes.Select(b => $"={b:X2}"));

    /// <summary>以固定的位元組填滿的亂數來源。</summary>
    public static void FixedRandom(Span<byte> buffer) => buffer.Fill(0x11);

    /// <summary><see cref="FixedRandom"/> 產生的 UUID。</summary>
    public const string FixedUuid = "11111111-1111-4111-9111-111111111111";
}
