using System.Text;
using MailDesk.Infrastructure.Contacts.VCard;
using static MailDesk.Infrastructure.Tests.Contacts.VCard.VCardSamples;

namespace MailDesk.Infrastructure.Tests.Contacts.VCard;

/// <summary>
/// vCard 的逐行模型：解析出的屬性保留群組前綴、名稱、參數與值的原文；不修改直接輸出時內容逐屬性相等；
/// 輸出的格式（CRLF、75 個位元組的折行、版本的位置）；無法解讀的輸入傳回明確的失敗結果而不擲出例外。
/// </summary>
public sealed class VCardDocumentTests
{
    [Theory]
    [InlineData(Apple30)]
    [InlineData(Modern40)]
    [InlineData(Minimal40)]
    public void A_card_written_without_changes_reads_back_with_every_property_equal(string vcard)
    {
        VCardDocument document = Parse(vcard);

        VCardDocument again = Reparse(document);

        Assert.Equal(Lines(document), Lines(again));
        Assert.Equal(document.Properties.Select(property => property.Value), again.Properties.Select(property => property.Value));
        Assert.Equal(document.Version, again.Version);
    }

    [Fact]
    public void Lines_are_written_exactly_as_they_were_read_except_for_folding()
    {
        Assert.Equal(Minimal40, Parse(Minimal40).ToText());
        Assert.Equal(Modern40, Parse(Modern40).ToText().Replace("\r\n ", string.Empty, StringComparison.Ordinal));
        Assert.Equal(Apple30, Parse(Apple30).ToText().Replace("\r\n ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void Each_property_keeps_its_group_name_parameters_and_escaped_value()
    {
        VCardDocument document = Parse(Apple30);

        VCardProperty email = document.Properties.First(property => property.Name == "EMAIL");
        Assert.Equal("item1", email.Group);
        Assert.Equal(["type=INTERNET", "type=WORK", "type=pref"], email.Parameters.Select(parameter => parameter.Text));
        Assert.Equal(["TYPE", "TYPE", "TYPE"], email.Parameters.Select(parameter => parameter.Name));
        Assert.Equal("item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.com", email.Line);

        VCardProperty label = document.Properties.First(property => property.Name == "X-ABLabel");
        Assert.Equal("item1", label.Group);
        Assert.Equal("_$!<Work>!$_", label.Value);

        VCardProperty note = document.Properties.Single(property => property.Name == "NOTE");
        Assert.Equal("第一行\\n第二行，含逗號\\, 與分號\\;", note.Value);

        Assert.Equal(VCardVersion.Version30, document.Version);
        Assert.DoesNotContain(document.Properties, property => property.Name == "VERSION");
    }

    [Fact]
    public void Quoted_parameter_values_keep_their_commas_and_unknown_parameters_are_kept()
    {
        VCardDocument document = Parse(Modern40);

        VCardProperty phone = document.Properties.First(property => property.Name == "TEL");
        Assert.Equal(["VALUE=uri", "TYPE=\"voice,cell\""], phone.Parameters.Select(parameter => parameter.Text));
        Assert.Equal(["voice,cell"], phone.Parameters[1].Values);

        VCardProperty unknown = document.Properties.Single(property => property.Name == "X-UNKNOWN");
        Assert.Equal("X-UNKNOWN;X-PARAM=1:value", unknown.Line);
    }

    [Fact]
    public void The_output_uses_crlf_utf8_without_a_bom_and_puts_the_version_right_after_begin()
    {
        const string Fastmail =
            "BEGIN:VCARD\n" +
            "FN:Bob\n" +
            "UID:abc\n" +
            "VERSION:3.0\n" +
            "EMAIL:bob@example.com\n" +
            "END:VCARD\n";

        byte[] output = Parse(Fastmail).ToBytes();

        Assert.False(output.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\nUID:abc\r\nEMAIL:bob@example.com\r\nEND:VCARD\r\n", Utf8.GetString(output));
    }

    [Fact]
    public void A_card_without_a_version_is_treated_as_3_0_and_written_with_one()
    {
        VCardDocument document = Parse("BEGIN:VCARD\r\nFN:Bob\r\nEND:VCARD\r\n");

        Assert.Equal(VCardVersion.Version30, document.Version);
        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\nEND:VCARD\r\n", document.ToText());
    }

    [Fact]
    public void Long_lines_are_folded_at_75_bytes_without_splitting_a_character_and_read_back_unchanged()
    {
        VCardDocument document = Parse(Apple30);
        string longNote = "NOTE:" + string.Concat(Enumerable.Repeat("會議紀錄與後續的追蹤事項", 8)) + "🙂 end";
        VCardDocument withLongNote = Parse(Apple30.Replace("NOTE:第一行\\n第二行，含逗號\\, 與分號\\;", longNote, StringComparison.Ordinal));

        foreach (VCardDocument card in new[] { document, withLongNote })
        {
            string text = card.ToText();
            string[] lines = text.Split("\r\n");
            Assert.Equal(string.Empty, lines[^1]);
            Assert.All(lines, line => Assert.True(Utf8.GetByteCount(line) <= 75, $"{Utf8.GetByteCount(line)} bytes: {line}"));
            Assert.DoesNotContain('�', text);
            Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Equal(Lines(card), Lines(Reparse(card)));
        }

        Assert.Contains(withLongNote.ToText().Split("\r\n"), line => line.StartsWith(' '));
        Assert.Equal(longNote, Reparse(withLongNote).Properties.Single(property => property.Name == "NOTE").Line);
    }

    [Fact]
    public void A_fold_that_splits_the_bytes_of_a_character_is_joined_before_decoding()
    {
        byte[] note = Utf8.GetBytes("NOTE:會議紀錄");
        int split = "NOTE:".Length + 4;
        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Amy\r\n"),
            .. note[..split],
            .. "\r\n "u8.ToArray(),
            .. note[split..],
            .. Encoding.ASCII.GetBytes("\r\nEND:VCARD\r\n"),
        ];

        VCardDocument document = Parse(content, Big5);

        Assert.Equal("會議紀錄", document.Properties.Single(property => property.Name == "NOTE").Value);
    }

    [Fact]
    public void A_version_2_1_card_with_quoted_printable_and_charsets_reads_back_with_every_property_equal()
    {
        string name = QuotedPrintable(Big5.GetBytes("陳;大文"));
        string note = QuotedPrintable(Utf8.GetBytes("會議紀錄\r\n第二行，這是一段很長的備註，讓編碼後的值超過一行的長度"));
        string vcard =
            "BEGIN:VCARD\r\n" +
            "VERSION:2.1\r\n" +
            $"N;CHARSET=BIG5;ENCODING=QUOTED-PRINTABLE:{name}\r\n" +
            "EMAIL;INTERNET;PREF:chan@example.com\r\n" +
            $"NOTE;CHARSET=UTF-8;QUOTED-PRINTABLE:{note[..60]}=\r\n" +
            $"{note[60..]}\r\n" +
            "TEL;CELL:0912345678\r\n" +
            "END:VCARD\r\n";

        VCardDocument document = Parse(Encoding.ASCII.GetBytes(vcard), Big5);
        VCardDocument again = Reparse(document);

        Assert.Equal(VCardVersion.Version21, document.Version);
        Assert.False(document.SupportsWriteBack);
        Assert.Equal("陳;大文", document.Properties[0].Value);
        Assert.Equal("會議紀錄\r\n第二行，這是一段很長的備註，讓編碼後的值超過一行的長度", document.Properties.Single(property => property.Name == "NOTE").Value);
        Assert.Equal([null, null], document.Properties[1].Parameters.Select(parameter => parameter.Name));
        Assert.Equal(Lines(document), Lines(again));
        Assert.Equal(document.Properties.Select(property => property.Value), again.Properties.Select(property => property.Value));
        Assert.All(document.ToText().Split("\r\n"), line => Assert.True(line.Length <= 75, line));
        Assert.Contains(document.ToText().Split("\r\n"), line => line.EndsWith('='));
    }

    [Fact]
    public void A_file_that_is_not_utf8_is_decoded_with_the_fallback_and_written_as_utf8()
    {
        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:"),
            .. Big5.GetBytes("林美玲"),
            .. Encoding.ASCII.GetBytes("\r\nTITLE;CHARSET=UTF-8:"),
            .. Utf8.GetBytes("經理"),
            .. Encoding.ASCII.GetBytes("\r\nEND:VCARD\r\n"),
        ];

        VCardDocument document = Parse(content, Big5);

        Assert.Equal(["FN:林美玲", "TITLE;CHARSET=UTF-8:經理"], Lines(document));
        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:林美玲\r\nTITLE;CHARSET=UTF-8:經理\r\nEND:VCARD\r\n", Utf8.GetString(document.ToBytes()));
    }

    [Fact]
    public void A_value_in_a_declared_charset_other_than_utf8_is_written_as_utf8_without_the_charset()
    {
        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Lin\r\nTITLE;CHARSET=BIG5;X-KEEP=1:"),
            .. Big5.GetBytes("經理"),
            .. Encoding.ASCII.GetBytes("\r\nNOTE;CHARSET=BIG5:plain ascii\r\nEND:VCARD\r\n"),
        ];

        VCardDocument document = Parse(content, Encoding.UTF8);

        Assert.Equal(["FN:Lin", "TITLE;X-KEEP=1:經理", "NOTE;CHARSET=BIG5:plain ascii"], Lines(document));
        Assert.Equal(Lines(document), Lines(Reparse(document)));
    }

    [Fact]
    public void Byte_order_marks_decide_the_encoding()
    {
        Assert.Equal("FN:張三", Parse([.. Encoding.UTF8.GetPreamble(), .. Utf8.GetBytes(Minimal40.Replace("Bob", "張三", StringComparison.Ordinal))], Big5).Properties[1].Line);
        Assert.Equal("FN:張三", Parse([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Minimal40.Replace("Bob", "張三", StringComparison.Ordinal))], Big5).Properties[1].Line);
    }

    [Fact]
    public void Every_card_of_a_file_is_parsed_separately_in_order()
    {
        string file = Minimal40 + "\r\n" + Modern40.Replace("\r\n", "\n", StringComparison.Ordinal) + "BEGIN:VCARD\r\nVERSION:3.0\r\nbroken line\r\nEND:VCARD\r\n" + Apple30;

        IReadOnlyList<VCardParseResult> results = VCardDocument.ParseAll(Utf8.GetBytes(file), Big5);

        Assert.Equal([true, true, false, true], results.Select(result => result.Succeeded));
        Assert.Equal(VCardParseError.Malformed, results[2].Error);
        Assert.Equal(Lines(Parse(Modern40)), Lines(results[1].Document!));
        Assert.Equal(VCardParseError.MultipleCards, VCardDocument.Parse(file).Error);
    }

    [Fact]
    public void The_size_limit_applies_to_each_card_of_a_file()
    {
        string large = "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Big\r\nNOTE:" + new string('x', VCardDocument.MaxBytes) + "\r\nEND:VCARD\r\n";

        IReadOnlyList<VCardParseResult> results = VCardDocument.ParseAll(Utf8.GetBytes(Minimal40 + large + Minimal40), Big5);

        Assert.Equal([null, VCardParseError.TooLarge, null], results.Select(result => result.Error));
    }

    [Fact]
    public void Input_over_one_megabyte_is_too_large()
    {
        string large = "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Big\r\nNOTE:" + new string('x', VCardDocument.MaxBytes) + "\r\nEND:VCARD\r\n";
        byte[] justOver = new byte[VCardDocument.MaxBytes + 1];

        Assert.Equal(VCardParseError.TooLarge, VCardDocument.Parse(large).Error);
        Assert.Equal(VCardParseError.TooLarge, VCardDocument.Parse(justOver, Encoding.UTF8).Error);
    }

    [Theory]
    [InlineData("", VCardParseError.NoCard)]
    [InlineData("FN:Bob\r\nEMAIL:bob@example.com\r\n", VCardParseError.NoCard)]
    [InlineData("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\nno colon here\r\nEND:VCARD\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nVERSION:3.0\r\n:no name\r\nEND:VCARD\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nVERSION:2.1\r\nFN:Bob\r\nAGENT:\r\nBEGIN:VCARD\r\nFN:Agent\r\nEND:VCARD\r\nEND:VCARD\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nVERSION:5.0\r\nFN:Bob\r\nEND:VCARD\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nVERSION:3.0\r\nVERSION:4.0\r\nFN:Bob\r\nEND:VCARD\r\n", VCardParseError.Malformed)]
    [InlineData("BEGIN:VCARD\r\nFN:A\r\nEND:VCARD\r\nBEGIN:VCARD\r\nFN:B\r\nEND:VCARD\r\n", VCardParseError.MultipleCards)]
    public void Input_that_cannot_be_read_gives_an_explicit_failure(string vcard, VCardParseError expected)
    {
        VCardParseResult result = VCardDocument.Parse(vcard);

        Assert.False(result.Succeeded);
        Assert.Null(result.Document);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public void Lines_around_a_card_are_ignored_and_names_and_values_of_the_boundaries_ignore_case_and_spaces()
    {
        VCardDocument document = Parse("garbage before\r\n\r\nbegin:vcard \r\nVERSION:4.0\r\nFN:Bob\r\nEnd: VCard\r\ntrailing text\r\n");

        Assert.Equal(["FN:Bob"], Lines(document));
    }

    [Fact]
    public void Every_prefix_of_the_samples_gives_a_result_without_throwing()
    {
        foreach (string sample in new[] { Apple30, Modern40 })
        {
            byte[] bytes = Utf8.GetBytes(sample);
            for (int length = 0; length <= bytes.Length; length++)
            {
                VCardParseResult result = VCardDocument.Parse(bytes.AsSpan(0, length), Big5);
                Assert.True(result.Succeeded == (result.Error is null));
                Assert.Equal(VCardDocument.ParseAll(bytes.AsSpan(0, length), Big5).Count > 0, result.Error != VCardParseError.NoCard);
            }
        }
    }
}
