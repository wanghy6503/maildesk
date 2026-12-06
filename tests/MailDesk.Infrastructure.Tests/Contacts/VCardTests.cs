using System.Text;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// vCard 的讀取與輸出：3.0、4.0 與常見的 2.1 寫法的基本欄位、折行、跳脫、Quoted-Printable 與字元集、多張卡片，
/// 以及 3.0 的輸出（UTF-8、CRLF、跳脫與 75 個位元組的折行）讀回時得到相同的欄位。
/// </summary>
public sealed class VCardTests
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    static VCardTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static Encoding Big5 => Encoding.GetEncoding(950);

    [Fact]
    public void A_version_3_card_gives_every_basic_field_with_folded_lines_and_escapes_undone()
    {
        string vcard =
            "BEGIN:VCARD\r\n" +
            "VERSION:3.0\r\n" +
            "FN:王小明\r\n" +
            "N:王;小明;;;\r\n" +
            "EMAIL;TYPE=INTERNET:ming@example.com\r\n" +
            "EMAIL;TYPE=INTERNET,PREF:boss@example.org\r\n" +
            "TEL;TYPE=CELL:+886 912 345 678\r\n" +
            "TEL;TYPE=WORK,VOICE:02-1234-5678\r\n" +
            "ORG:Contoso\\, Ltd.;Sales\r\n" +
            "TITLE:Manager\\; Asia\r\n" +
            "NOTE:第一行\\n第二行 with a backslash \\\\ and a long text that is\r\n" +
            "  folded onto the next line\r\n" +
            "END:VCARD\r\n";

        ContactFields card = Assert.Single(Read(vcard));

        Assert.Equal(
            new ContactFields
            {
                DisplayName = "王小明",
                EmailAddresses = ["boss@example.org", "ming@example.com"],
                PhoneNumbers = ["+886 912 345 678", "02-1234-5678"],
                Company = "Contoso, Ltd., Sales",
                JobTitle = "Manager; Asia",
                Note = "第一行\n第二行 with a backslash \\ and a long text that is folded onto the next line",
            },
            card);
    }

    [Fact]
    public void A_version_4_card_orders_addresses_by_preference_and_reads_uri_phones_quoted_parameters_and_groups()
    {
        string vcard =
            "BEGIN:VCARD\n" +
            "VERSION:4.0\n" +
            "N:Gump;Forrest;;Mr.;\n" +
            "item1.EMAIL;TYPE=work;PREF=2:forrest@example.com\n" +
            "EMAIL;TYPE=home:fg@example.net\n" +
            "item2.EMAIL;PREF=1;TYPE=\"home,internet\":gump@example.org\n" +
            "TEL;VALUE=uri;TYPE=\"voice,home\":tel:+1-555-555-5555\n" +
            "ORG:Bubba Gump Shrimp Co.\n" +
            "TITLE:Shrimp Man\n" +
            "END:VCARD\n";

        ContactFields card = Assert.Single(Read(vcard));

        Assert.Equal("Forrest Gump", card.DisplayName);
        Assert.Equal(["gump@example.org", "forrest@example.com", "fg@example.net"], card.EmailAddresses);
        Assert.Equal(["+1-555-555-5555"], card.PhoneNumbers);
        Assert.Equal("Bubba Gump Shrimp Co.", card.Company);
        Assert.Equal("Shrimp Man", card.JobTitle);
    }

    [Fact]
    public void A_version_2_1_card_decodes_quoted_printable_with_its_charset_and_soft_line_breaks()
    {
        string name = QuotedPrintable(Big5.GetBytes("陳大文"));
        string note = QuotedPrintable(Utf8.GetBytes("會議紀錄\r\n第二行"));
        string vcard =
            "BEGIN:VCARD\r\n" +
            "VERSION:2.1\r\n" +
            $"FN;CHARSET=BIG5;ENCODING=QUOTED-PRINTABLE:{name}\r\n" +
            "EMAIL;INTERNET;PREF:chan@example.com\r\n" +
            $"NOTE;CHARSET=UTF-8;QUOTED-PRINTABLE:{note[..12]}=\r\n" +
            $"{note[12..]}\r\n" +
            "TEL;CELL:0912345678\r\n" +
            "END:VCARD\r\n";

        ContactFields card = Assert.Single(Read(vcard));

        Assert.Equal("陳大文", card.DisplayName);
        Assert.Equal(["chan@example.com"], card.EmailAddresses);
        Assert.Equal("會議紀錄\n第二行", card.Note);
        Assert.Equal(["0912345678"], card.PhoneNumbers);
    }

    [Fact]
    public void A_file_that_is_not_utf8_is_read_with_the_fallback_encoding_unless_a_property_declares_one()
    {
        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:"),
            .. Big5.GetBytes("林美玲"),
            .. Encoding.ASCII.GetBytes("\r\nTITLE;CHARSET=UTF-8:"),
            .. Utf8.GetBytes("經理"),
            .. Encoding.ASCII.GetBytes("\r\nEMAIL:lin@example.com\r\nEND:VCARD\r\n"),
        ];

        ContactFields card = Assert.Single(VCardReader.Read(content, Big5));

        Assert.Equal("林美玲", card.DisplayName);
        Assert.Equal("經理", card.JobTitle);
    }

    [Fact]
    public void Byte_order_marks_decide_the_encoding_of_the_file()
    {
        const string Vcard = "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:張三\r\nEMAIL:zhang@example.com\r\nEND:VCARD\r\n";

        Assert.Equal("張三", Assert.Single(VCardReader.Read([.. Encoding.UTF8.GetPreamble(), .. Utf8.GetBytes(Vcard)], Big5)).DisplayName);
        Assert.Equal("張三", Assert.Single(VCardReader.Read([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Vcard)], Big5)).DisplayName);
    }

    [Fact]
    public void Every_card_of_a_file_is_read_in_order_and_a_missing_end_still_counts()
    {
        string vcard =
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Amy\r\nEMAIL:amy@example.com\r\nEND:VCARD\r\n" +
            "\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\nEMAIL:bob@example.com\r\n" +
            "AGENT:BEGIN:VCARD\r\n" +
            "END:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Carol\r\nEMAIL:carol@example.com\r\n";

        IReadOnlyList<ContactFields> cards = Read(vcard);

        Assert.Equal(["Amy", "Bob", "Carol"], cards.Select(card => card.DisplayName));
        Assert.Equal(["carol@example.com"], cards[2].EmailAddresses);
    }

    [Theory]
    [InlineData("N:王;小明;;;", "王小明")]
    [InlineData("N:Chen;Amy;Lee;Dr.;", "Amy Chen")]
    [InlineData("N:Chen;;;;", "Chen")]
    [InlineData("N:;;;;", "")]
    public void Without_a_formatted_name_the_name_is_made_of_the_structured_name(string structured, string expected)
    {
        ContactFields card = Assert.Single(Read($"BEGIN:VCARD\r\nVERSION:3.0\r\n{structured}\r\nEMAIL:x@example.com\r\nEND:VCARD\r\n"));

        Assert.Equal(expected, card.DisplayName);
    }

    [Fact]
    public void A_formatted_name_that_is_only_an_address_of_a_card_without_a_structured_name_means_no_name()
    {
        ContactFields card = Assert.Single(Read("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:X@example.com\r\nN:;;;;\r\nEMAIL:x@example.com\r\nEND:VCARD\r\n"));

        Assert.Equal(string.Empty, card.DisplayName);
    }

    [Fact]
    public void The_output_is_version_3_in_utf8_without_a_bom_with_crlf_and_escaped_text()
    {
        byte[] output = VCardWriter.Write(
        [
            new ContactFields
            {
                DisplayName = "Chen, Amy",
                EmailAddresses = ["amy@example.com", "amy.chen@example.org"],
                PhoneNumbers = ["+886 2 1234 5678"],
                Company = "Contoso; Asia",
                JobTitle = "C:\\Lead",
                Note = "line one\nline two",
            },
        ]);

        Assert.False(output.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        string text = Utf8.GetString(output);
        Assert.Equal(
            "BEGIN:VCARD\r\n" +
            "VERSION:3.0\r\n" +
            "FN:Chen\\, Amy\r\n" +
            "N:;Chen\\, Amy;;;\r\n" +
            "EMAIL;TYPE=INTERNET,PREF:amy@example.com\r\n" +
            "EMAIL;TYPE=INTERNET:amy.chen@example.org\r\n" +
            "TEL:+886 2 1234 5678\r\n" +
            "ORG:Contoso\\; Asia\r\n" +
            "TITLE:C:\\\\Lead\r\n" +
            "NOTE:line one\\nline two\r\n" +
            "END:VCARD\r\n",
            text);
    }

    [Fact]
    public void Long_lines_are_folded_at_75_bytes_without_splitting_a_character()
    {
        string note = string.Concat(Enumerable.Repeat("會議紀錄與後續的追蹤事項", 8)) + "🙂 end";
        byte[] output = VCardWriter.Write([new ContactFields { DisplayName = "Amy", EmailAddresses = ["amy@example.com"], Note = note }]);

        string[] lines = Utf8.GetString(output).Split("\r\n");
        Assert.All(lines, line => Assert.True(Utf8.GetByteCount(line) <= 75, $"{Utf8.GetByteCount(line)} bytes: {line}"));
        Assert.Contains(lines, line => line.StartsWith(' '));
        Assert.DoesNotContain('\uFFFD', Utf8.GetString(output));
        Assert.Equal(note, Assert.Single(VCardReader.Read(output, Big5)).Note);
    }

    [Fact]
    public void A_contact_without_a_name_is_written_with_its_address_and_read_back_without_a_name()
    {
        var fields = new ContactFields { EmailAddresses = ["nobody@example.com"] };

        byte[] output = VCardWriter.Write([fields]);

        Assert.Contains("FN:nobody@example.com\r\n", Utf8.GetString(output), StringComparison.Ordinal);
        Assert.Equal(fields, Assert.Single(VCardReader.Read(output, Big5)));
    }

    [Fact]
    public void Writing_and_reading_back_gives_the_same_fields_for_chinese_escapes_and_several_addresses()
    {
        ContactFields[] contacts =
        [
            new()
            {
                DisplayName = "王小明",
                EmailAddresses = ["ming@example.com", "Ming.Wang@example.org", "mw@example.net"],
                PhoneNumbers = ["0912-345-678", "+886 2 2345 6789"],
                Company = "台灣科技, 股份有限公司; 研發部",
                JobTitle = "資深工程師 \\ 組長",
                Note = "第一行\n第二行，含有逗號, 分號; 與反斜線 \\n 字樣",
            },
            new() { DisplayName = "Amy", EmailAddresses = ["amy@example.com"] },
        ];

        IReadOnlyList<ContactFields> read = VCardReader.Read(VCardWriter.Write(contacts), Big5);

        Assert.Equal(contacts, read);
    }

    [Fact]
    public void Version_3_and_4_cards_read_written_and_read_again_keep_their_fields()
    {
        string vcard =
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:李四\r\nEMAIL;TYPE=PREF:li@example.com\r\nEMAIL:si@example.org\r\nTEL:02-8765-4321\r\nORG:範例公司\r\nTITLE:經理\r\nNOTE:備註\\n第二行\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Bob Smith\r\nEMAIL;PREF=1:bob@example.com\r\nTEL;VALUE=uri:tel:+1-202-555-0100\r\nNOTE:Likes\\, a lot\r\nEND:VCARD\r\n";

        IReadOnlyList<ContactFields> first = Read(vcard);
        IReadOnlyList<ContactFields> again = VCardReader.Read(VCardWriter.Write(first), Big5);

        Assert.Equal(2, first.Count);
        Assert.Equal(first, again);
        Assert.Equal(["li@example.com", "si@example.org"], again[0].EmailAddresses);
        Assert.Equal("Likes, a lot", again[1].Note);
    }

    private static IReadOnlyList<ContactFields> Read(string vcard) => VCardReader.Read(Utf8.GetBytes(vcard), Big5);

    private static string QuotedPrintable(byte[] bytes) => string.Concat(bytes.Select(b => $"={b:X2}"));
}
