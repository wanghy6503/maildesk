using System.Text;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Mime.MimeTesting;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>
/// MIME 結構到 MIME 部分的對應與內文解碼的快照：每個樣本以 MimeKit 解析、模擬伺服器的 BODYSTRUCTURE 與 ENVELOPE 後對應，
/// 再依記錄的部分編號下載、解除傳輸編碼並解碼文字。樣本都是虛構的內容。
/// </summary>
public sealed class MimeSnapshotTests
{
    [Fact]
    public void Mixed_with_alternative_and_related_picks_html_as_body_with_an_inline_image_and_a_chinese_rfc2231_attachment()
    {
        string html = "<html><head><title>內部標題</title><style>p { color: red; }</style></head>"
            + "<body><p>請在<b>週五</b>前確認&nbsp;附件中的數字。</p><img src=\"cid:chart@example.com\"></body></html>";
        string raw = $"""
            From: {Word(Encoding.UTF8, "utf-8", "王小明")} <xiaoming.wang@example.com>
            To: Bob Example <bob@example.org>
            Subject: {Word(Encoding.UTF8, "utf-8", "季度報告與附件")}
            Date: Mon, 05 Jan 2026 09:00:00 +0800
            Message-ID: <nested-1@example.com>
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="mixed"

            --mixed
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain; charset=utf-8
            Content-Transfer-Encoding: quoted-printable

            {QuotedPrintable(Encoding.UTF8, "請在週五前確認附件中的數字。")}
            --alt
            Content-Type: multipart/related; boundary="rel"; type="text/html"

            --rel
            Content-Type: text/html; charset=utf-8
            Content-Transfer-Encoding: base64

            {Base64(Encoding.UTF8, html)}
            --rel
            Content-Type: image/png
            Content-ID: <chart@example.com>
            Content-Transfer-Encoding: base64

            iVBORw0KGgo=
            --rel--

            --alt--

            --mixed
            Content-Type: application/pdf; name*=utf-8''{Percent(Encoding.UTF8, "季度報告.pdf")}
            Content-Disposition: attachment; filename*=utf-8''{Percent(Encoding.UTF8, "季度報告.pdf")}
            Content-Transfer-Encoding: base64

            JVBERi0xLjQK
            --mixed--

            """;

        AssertSnapshot(
            raw,
            """
            subject: 季度報告與附件
            from: 王小明 <xiaoming.wang@example.com>
            1.1 text/plain Other charset=utf-8
            1.2.1 text/html Body charset=utf-8
            1.2.2 image/png Inline cid=chart@example.com
            2 application/pdf Attachment file=季度報告.pdf
            body 1.2.1 utf-8 Declared: 請在週五前確認 附件中的數字。
            """);
    }

    [Fact]
    public void Big5_subject_display_name_body_and_encoded_word_file_name_decode()
    {
        string raw = $"""
            From: {Word(Big5, "big5", "李小華")} <xiaohua.li@example.org>
            To: {Word(Big5, "big5", "王小明")} <xiaoming.wang@example.com>
            Subject: {Word(Big5, "big5", "週五午餐聚會")}
            Message-ID: <big5-1@example.org>
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/plain; charset=big5
            Content-Transfer-Encoding: base64

            {Base64(Big5, "會議改到下午三點，地點不變。")}
            --b
            Content-Type: application/octet-stream; name="{Word(Big5, "big5", "菜單.txt")}"
            Content-Transfer-Encoding: base64

            AAAA
            --b--

            """;

        AssertSnapshot(
            raw,
            """
            subject: 週五午餐聚會
            from: 李小華 <xiaohua.li@example.org>
            1 text/plain Body charset=big5
            2 application/octet-stream Attachment file=菜單.txt
            body 1 big5 Declared: 會議改到下午三點，地點不變。
            """);
    }

    [Fact]
    public void Gb18030_subject_and_name_decode_and_the_x_gbk_body_charset_is_normalized()
    {
        string raw = $"""
            From: {Word(Gb18030, "gb2312", "张三")} <san.zhang@example.net>
            To: si.li@example.com
            Subject: {Word(Gb18030, "gb18030", "专案启动会议纪录")}
            Message-ID: <gb-1@example.net>
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/html; charset="x-gbk"
            Content-Transfer-Encoding: quoted-printable

            {QuotedPrintable(Gb18030, "<p>这份草稿还需要法务部门审阅。</p>")}
            --b
            Content-Type: application/msword
            Content-Disposition: attachment; filename*=gb18030''{Percent(Gb18030, "会议纪录.doc")}
            Content-Transfer-Encoding: base64

            AAAA
            --b--

            """;

        AssertSnapshot(
            raw,
            """
            subject: 专案启动会议纪录
            from: 张三 <san.zhang@example.net>
            1 text/html Body charset=gb18030
            2 application/msword Attachment file=会议纪录.doc
            body 1 gb18030 Declared: 这份草稿还需要法务部门审阅。
            """);
    }

    [Fact]
    public void Segmented_rfc2231_file_names_join_and_a_big5_rfc2231_name_decodes()
    {
        string raw = $"""
            From: alice@example.com
            Subject: Files
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/plain; charset=us-ascii

            See the attached files.
            --b
            Content-Type: application/pdf
            Content-Disposition: attachment;
             filename*0*=utf-8''{Percent(Encoding.UTF8, "專案啟動")};
             filename*1*={Percent(Encoding.UTF8, "會議紀錄")};
             filename*2=".pdf"
            Content-Transfer-Encoding: base64

            JVBERi0xLjQK
            --b
            Content-Type: application/vnd.ms-excel; name*=big5''{Percent(Big5, "季度預算.xls")}
            Content-Disposition: attachment
            Content-Transfer-Encoding: base64

            AAAA
            --b--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Files
            from: alice@example.com
            1 text/plain Body charset=windows-1252
            2 application/pdf Attachment file=專案啟動會議紀錄.pdf
            3 application/vnd.ms-excel Attachment file=季度預算.xls
            body 1 windows-1252 Declared: See the attached files.
            """);
    }

    [Fact]
    public void Html_only_message_is_one_quoted_printable_body_without_script_text()
    {
        string html = "<!DOCTYPE html><html><body><h1>出差行程確認</h1><p>班機 &amp; 飯店已訂好。</p><script>alert('x')</script></body></html>";
        string raw = $"""
            From: carol@example.net
            Subject: Itinerary
            MIME-Version: 1.0
            Content-Type: text/html; charset=UTF-8
            Content-Transfer-Encoding: quoted-printable

            {QuotedPrintable(Encoding.UTF8, html)}
            """;

        AssertSnapshot(
            raw,
            """
            subject: Itinerary
            from: carol@example.net
            1 text/html Body charset=utf-8
            body 1 utf-8 Declared: 出差行程確認 班機 & 飯店已訂好。
            """);
    }

    [Fact]
    public void Plain_text_only_message_is_one_eight_bit_body()
    {
        string raw = """
            From: dave@example.com
            Subject: Note
            MIME-Version: 1.0
            Content-Type: text/plain; charset=utf-8; format=flowed
            Content-Transfer-Encoding: 8bit

            如果有遺漏的地方請告訴我。
            Thanks.

            """;

        AssertSnapshot(
            raw,
            """
            subject: Note
            from: dave@example.com
            1 text/plain Body charset=utf-8
            body 1 utf-8 Declared: 如果有遺漏的地方請告訴我。 Thanks.
            """);
    }

    [Fact]
    public void Attachment_only_message_has_a_single_attachment_part_and_no_body()
    {
        string raw = """
            From: alice@example.com
            Subject: Scan
            MIME-Version: 1.0
            Content-Type: application/pdf; name="scan.pdf"
            Content-Disposition: attachment; filename="scan.pdf"
            Content-Transfer-Encoding: base64

            JVBERi0xLjQK

            """;

        AssertSnapshot(
            raw,
            """
            subject: Scan
            from: alice@example.com
            1 application/pdf Attachment file=scan.pdf
            """);
    }

    [Fact]
    public void Forwarded_message_is_one_attachment_and_its_parts_are_not_expanded()
    {
        string raw = $"""
            From: bob@example.org
            Subject: Fwd: Inner
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="outer"

            --outer
            Content-Type: text/plain; charset=utf-8
            Content-Transfer-Encoding: base64

            {Base64(Encoding.UTF8, "請參考轉寄的郵件。")}
            --outer
            Content-Type: message/rfc822

            From: carol@example.net
            Subject: Inner
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary="inner"

            --inner
            Content-Type: text/plain; charset=us-ascii

            inner text
            --inner
            Content-Type: text/html; charset=us-ascii

            <p>inner html</p>
            --inner--

            --outer--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Fwd: Inner
            from: bob@example.org
            1 text/plain Body charset=utf-8
            2 message/rfc822 Attachment
            body 1 utf-8 Declared: 請參考轉寄的郵件。
            """);
    }

    [Fact]
    public void Wrongly_declared_and_unknown_charsets_decode_as_utf8_when_valid_and_otherwise_by_declaration_or_latin1()
    {
        string raw = $"""
            From: alice@example.com
            Subject: Charsets
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/plain; charset=big5
            Content-Transfer-Encoding: base64

            {Base64(Encoding.UTF8, "宣告是 Big5，實際是 UTF-8。")}
            --b
            Content-Type: text/plain; charset=iso-8859-1
            Content-Transfer-Encoding: base64

            {Base64(Big5, "季度報告")}
            --b
            Content-Type: text/plain; charset=x-no-such-charset
            Content-Transfer-Encoding: base64

            {Base64(Encoding.UTF8, "不存在的字元集")}
            --b
            Content-Type: text/plain; charset=x-no-such-charset
            Content-Transfer-Encoding: base64

            {Base64(Big5, "季度報告")}
            --b--

            """;

        // 宣告 ISO-8859-1 而實際是 Big5、不認得的名稱而內容不是 UTF-8：無法可靠地分辨，依規則以 windows-1252 解碼，
        // 內容檔案保存原始位元組，之後仍可重新解碼
        string big5AsLatin1 = Windows1252.GetString(Big5.GetBytes("季度報告"));
        AssertSnapshot(
            raw,
            $"""
            subject: Charsets
            from: alice@example.com
            1 text/plain Body charset=big5
            2 text/plain Body charset=windows-1252
            3 text/plain Body charset=x-no-such-charset
            4 text/plain Body charset=x-no-such-charset
            body 1 utf-8 Utf8DespiteDeclaration: 宣告是 Big5，實際是 UTF-8。
            body 2 windows-1252 Declared: {big5AsLatin1}
            body 3 utf-8 UnrecognizedAsUtf8: 不存在的字元集
            body 4 windows-1252 UnrecognizedAsLatin1: {big5AsLatin1}
            problem: UnrecognizedCharset 3 x-no-such-charset
            problem: UnrecognizedCharset 4 x-no-such-charset
            """);
    }

    [Fact]
    public void Alternative_whose_html_version_is_mixed_keeps_both_html_parts_as_body_and_the_pdf_as_attachment()
    {
        string raw = """
            From: alice@example.com
            Subject: Photos
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain; charset=us-ascii

            Before the file. After the file.
            --alt
            Content-Type: multipart/mixed; boundary="mix"

            --mix
            Content-Type: text/html; charset=us-ascii

            <p>Before the file.</p>
            --mix
            Content-Type: application/pdf; name="plan.pdf"
            Content-Disposition: inline; filename="plan.pdf"
            Content-Transfer-Encoding: base64

            JVBERi0xLjQK
            --mix
            Content-Type: text/html; charset=us-ascii

            <p>After the file.</p>
            --mix--

            --alt--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Photos
            from: alice@example.com
            1 text/plain Other charset=windows-1252
            2.1 text/html Body charset=windows-1252
            2.2 application/pdf Attachment file=plan.pdf
            2.3 text/html Body charset=windows-1252
            body 2.1 windows-1252 Declared: Before the file.
            body 2.3 windows-1252 Declared: After the file.
            """);
    }

    [Fact]
    public void Signature_of_a_signed_message_is_other_even_with_a_file_name()
    {
        string raw = """
            From: alice@example.com
            Subject: Signed
            MIME-Version: 1.0
            Content-Type: multipart/signed; protocol="application/pkcs7-signature"; micalg=sha-256; boundary="sig"

            --sig
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain; charset=us-ascii

            Signed text
            --alt
            Content-Type: text/html; charset=us-ascii

            <p>Signed html</p>
            --alt--

            --sig
            Content-Type: application/pkcs7-signature; name="smime.p7s"
            Content-Disposition: attachment; filename="smime.p7s"
            Content-Transfer-Encoding: base64

            AAAA
            --sig--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Signed
            from: alice@example.com
            1.1 text/plain Other charset=windows-1252
            1.2 text/html Body charset=windows-1252
            2 application/pkcs7-signature Other file=smime.p7s
            body 1.2 windows-1252 Declared: Signed html
            """);
    }

    [Fact]
    public void Images_are_inline_with_an_inline_disposition_attachments_with_a_name_and_other_without_either()
    {
        string raw = """
            From: alice@example.com
            Subject: Images
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/plain; charset=utf-8

            Three images.
            --b
            Content-Type: image/jpeg
            Content-Disposition: inline; filename="photo.jpg"
            Content-Transfer-Encoding: base64

            /9j/4A==
            --b
            Content-Type: image/png
            Content-Transfer-Encoding: base64

            iVBORw0KGgo=
            --b
            Content-Type: image/gif; name="diagram.gif"
            Content-Transfer-Encoding: base64

            R0lGODlh
            --b
            Content-Type: text/plain; charset=utf-8
            Content-Disposition: inline; filename="notes.txt"

            Notes kept as a file.
            --b--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Images
            from: alice@example.com
            1 text/plain Body charset=utf-8
            2 image/jpeg Inline file=photo.jpg
            3 image/png Other
            4 image/gif Attachment file=diagram.gif
            5 text/plain Attachment charset=utf-8 file=notes.txt
            body 1 utf-8 Declared: Three images.
            """);
    }

    [Fact]
    public void Related_root_is_the_part_named_by_the_start_parameter()
    {
        string raw = """
            From: alice@example.com
            Subject: Start
            MIME-Version: 1.0
            Content-Type: multipart/related; boundary="rel"; start="<root@example.com>"

            --rel
            Content-Type: image/png
            Content-ID: <logo@example.com>
            Content-Transfer-Encoding: base64

            iVBORw0KGgo=
            --rel
            Content-Type: text/html; charset=utf-8
            Content-ID: <root@example.com>

            <p>Root <img src="cid:logo@example.com"></p>
            --rel--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Start
            from: alice@example.com
            1 image/png Inline cid=logo@example.com
            2 text/html Body charset=utf-8 cid=root@example.com
            body 2 utf-8 Declared: Root
            """);
    }

    [Fact]
    public void Alternative_without_html_picks_plain_text_and_leaves_the_calendar_as_other()
    {
        string raw = """
            From: alice@example.com
            Subject: Invitation
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain; charset=utf-8

            Meeting at three.
            --alt
            Content-Type: text/calendar; charset=utf-8; method=REQUEST

            BEGIN:VCALENDAR
            END:VCALENDAR
            --alt--

            """;

        AssertSnapshot(
            raw,
            """
            subject: Invitation
            from: alice@example.com
            1 text/plain Body charset=utf-8
            2 text/calendar Other charset=utf-8
            body 1 utf-8 Declared: Meeting at three.
            """);
    }

    [Fact]
    public void Malformed_message_maps_with_problems_instead_of_throwing()
    {
        // 主旨的編碼字損壞、日期無法解析、不認得的傳輸編碼與字元集、缺少結束分界
        string raw = """
            From: alice@example.com
            Subject: =?utf-8?B?!!broken?= tail
            Date: not a date
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b"

            --b
            Content-Type: text/plain; charset="unknown-8bit"
            Content-Transfer-Encoding: x-custom

            body
            --b
            Content-Type: application/octet-stream
            Content-Disposition: attachment; filename*=x-unknown''%E5%AD%A3%E5%BA%A6.bin

            AAAA

            """;

        MimeMessage message = Parse(raw);
        FullMessageSummary summary = Summary(message);

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        Assert.Null(mapping.Message.Date);
        Assert.Equal(summary.Envelope!.Subject, mapping.Message.Subject);
        Assert.Equal(["1", "2"], mapping.Message.Parts.Select(p => p.Section));
        Assert.Equal(
            [
                new MessageDataProblem(MessageDataIssue.UnrecognizedCharset, "1", "unknown-8bit"),
                new MessageDataProblem(MessageDataIssue.UnrecognizedTransferEncoding, "1", "x-custom"),
            ],
            mapping.Problems);
    }

    private static void AssertSnapshot(string raw, string expected)
    {
        MimeMessage message = Parse(raw);
        FullMessageSummary summary = Summary(message);

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        Assert.Equal(expected.ReplaceLineEndings("\n"), Render(mapping, message, summary));
    }
}
