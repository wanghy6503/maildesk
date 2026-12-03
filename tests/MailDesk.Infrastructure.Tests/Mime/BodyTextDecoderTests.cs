using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging;
using static MailDesk.Infrastructure.Tests.Mime.MimeTesting;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>內文位元組依宣告的字元集解碼：名稱的別名與正規化、位元組順序記號、錯誤的宣告、不認得的名稱與日誌。</summary>
public sealed class BodyTextDecoderTests
{
    private readonly RecordingLogger<BodyTextDecoder> _log = new();
    private readonly BodyTextDecoder _decoder;

    public BodyTextDecoderTests() => _decoder = new BodyTextDecoder(_log);

    public static TheoryData<string, string, string> Aliases => new()
    {
        { "big5", "big5", "會議改到下午三點" },
        { " \"Big5\" ", "big5", "會議改到下午三點" },
        { "'BIG5'", "big5", "會議改到下午三點" },
        { "big5-hkscs", "big5", "會議改到下午三點" },
        { "x-x-big5", "big5", "會議改到下午三點" },
        { "cp950", "big5", "會議改到下午三點" },
        { "gb2312", "gb18030", "会议改到下午三点" },
        { "GB2312", "gb18030", "会议改到下午三点" },
        { "x-gbk", "gb18030", "会议改到下午三点" },
        { "gbk", "gb18030", "会议改到下午三点" },
        { "cp936", "gb18030", "会议改到下午三点" },
        { "gb18030", "gb18030", "会议改到下午三点" },
        { "ks_c_5601-1987", "ks_c_5601-1987", "회의는 세 시로 변경" },
        { "euc-kr", "ks_c_5601-1987", "회의는 세 시로 변경" },
        { "shift_jis", "shift_jis", "会議は三時に変更" },
        { "cp932", "shift_jis", "会議は三時に変更" },
        { "utf8", "utf-8", "會議改到下午三點" },
        { "UTF-8", "utf-8", "會議改到下午三點" },
        { "utf-8;", "utf-8", "會議改到下午三點" },
        { "iso-8859-1", "windows-1252", "café “quoted”" },
        { "us-ascii", "windows-1252", "café “quoted”" },
        { "cp1252", "windows-1252", "café “quoted”" },
        { "windows-1252", "windows-1252", "café “quoted”" },
        { "iso-8859-2", "iso-8859-2", "Łódź" },
        { "koi8-r", "koi8-r", "Привет" },
    };

    [Theory]
    [MemberData(nameof(Aliases))]
    public void Declared_charset_names_and_aliases_decode_with_the_normalized_encoding(string declared, string charset, string text)
    {
        Encoding encoding = CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset);

        DecodedText decoded = _decoder.Decode(encoding.GetBytes(text), declared, new MessageId(1), "1");

        Assert.Equal(new DecodedText(text, charset, CharsetDecision.Declared), decoded);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void Utf8_content_declared_as_a_legacy_charset_decodes_as_utf8_and_is_logged()
    {
        DecodedText decoded = _decoder.Decode(Encoding.UTF8.GetBytes("宣告是 Big5，實際是 UTF-8。"), "big5", new MessageId(42), "1.2");

        Assert.Equal(new DecodedText("宣告是 Big5，實際是 UTF-8。", "utf-8", CharsetDecision.Utf8DespiteDeclaration), decoded);
        LogEntry entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("Body part 1.2 of message 42 declares charset big5; decoded as utf-8 (Utf8DespiteDeclaration)", entry.Message);
    }

    [Fact]
    public void Ascii_content_follows_the_declaration_without_a_log()
    {
        DecodedText decoded = _decoder.Decode("plain ascii"u8, "big5", new MessageId(1), "1");

        Assert.Equal(new DecodedText("plain ascii", "big5", CharsetDecision.Declared), decoded);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void Big5_declared_as_latin1_cannot_be_detected_and_decodes_as_windows_1252()
    {
        byte[] big5 = Big5.GetBytes("季度報告");

        DecodedText decoded = _decoder.Decode(big5, "iso-8859-1", new MessageId(1), "1");

        Assert.Equal(new DecodedText(Windows1252.GetString(big5), "windows-1252", CharsetDecision.Declared), decoded);
    }

    [Fact]
    public void Invalid_bytes_in_the_declared_charset_become_replacement_characters()
    {
        byte[] content = [.. Big5.GetBytes("季度"), 0xA4];

        DecodedText big5 = _decoder.Decode(content, "big5", new MessageId(1), "1");
        DecodedText utf8 = _decoder.Decode([0x41, 0xC3, 0x28, 0x42], "utf-8", new MessageId(1), "2");

        Assert.Equal("季度\uFFFD", big5.Text);
        Assert.Equal("A\uFFFD(B", utf8.Text);
        Assert.Equal(CharsetDecision.Declared, utf8.Decision);
    }

    [Fact]
    public void Unrecognized_charset_decodes_as_utf8_when_valid_and_otherwise_as_latin1_and_both_are_logged()
    {
        DecodedText utf8 = _decoder.Decode(Encoding.UTF8.GetBytes("不存在的字元集"), "x-no-such", new MessageId(5), "1");
        DecodedText latin1 = _decoder.Decode(Big5.GetBytes("季度報告"), "x-no-such", new MessageId(5), "2");

        Assert.Equal(new DecodedText("不存在的字元集", "utf-8", CharsetDecision.UnrecognizedAsUtf8), utf8);
        Assert.Equal(new DecodedText(Windows1252.GetString(Big5.GetBytes("季度報告")), "windows-1252", CharsetDecision.UnrecognizedAsLatin1), latin1);
        Assert.Equal(
            [
                "Body part 1 of message 5 declares charset x-no-such; decoded as utf-8 (UnrecognizedAsUtf8)",
                "Body part 2 of message 5 declares charset x-no-such; decoded as windows-1252 (UnrecognizedAsLatin1)",
            ],
            _log.Entries.Select(e => e.Message));
    }

    [Fact]
    public void Missing_charset_is_us_ascii_so_utf8_content_is_detected_and_other_bytes_are_windows_1252()
    {
        DecodedText utf8 = _decoder.Decode(Encoding.UTF8.GetBytes("沒有宣告"), null, new MessageId(1), "1");
        DecodedText latin1 = _decoder.Decode(Windows1252.GetBytes("café"), "  ", new MessageId(1), "1");

        Assert.Equal(new DecodedText("沒有宣告", "utf-8", CharsetDecision.Utf8DespiteDeclaration), utf8);
        Assert.Equal(new DecodedText("café", "windows-1252", CharsetDecision.Declared), latin1);
    }

    [Fact]
    public void Byte_order_mark_wins_over_the_declaration_and_is_removed()
    {
        DecodedText utf8 = _decoder.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("記號")], "big5", new MessageId(1), "1");
        DecodedText utf16 = _decoder.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("記號")], "us-ascii", new MessageId(1), "1");
        DecodedText utf16Big = _decoder.Decode([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("記號")], null, new MessageId(1), "1");

        Assert.Equal(new DecodedText("記號", "utf-8", CharsetDecision.ByteOrderMark), utf8);
        Assert.Equal(new DecodedText("記號", "utf-16", CharsetDecision.ByteOrderMark), utf16);
        Assert.Equal(new DecodedText("記號", "utf-16be", CharsetDecision.ByteOrderMark), utf16Big);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void Log_carries_only_sanitized_protocol_values_and_never_the_text()
    {
        string hostile = "x-evil\r\nFAKE LOG LINE " + new string('a', 100);

        _decoder.Decode(Encoding.UTF8.GetBytes("機密內容 secret body"), hostile, new MessageId(3), "1\r\n2");

        string message = Assert.Single(_log.Entries).Message;
        Assert.DoesNotContain("機密內容", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", message, StringComparison.Ordinal);
        Assert.Equal("Body part 1??2 of message 3 declares charset x-evil??FAKE LOG LINE aaaaaaaaaaaaaaaaaa...; decoded as utf-8 (UnrecognizedAsUtf8)", message);
    }

    [Fact]
    public void Empty_content_decodes_to_an_empty_string()
    {
        Assert.Equal(new DecodedText(string.Empty, "big5", CharsetDecision.Declared), _decoder.Decode([], "big5", new MessageId(1), "1"));
    }
}
