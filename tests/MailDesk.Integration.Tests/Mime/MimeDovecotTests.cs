using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Integration.Tests.Mime;

/// <summary>
/// 以真實的 BODYSTRUCTURE 驗證 MIME 建模：樣本附加到 Dovecot，以 IMAP 配接器抓取完整摘要後對應，結果與直接由 MIME 推得的預期一致；
/// 再依每個部分的編號下載，下載到的原始位元組等於 MIME 中同一個位置的部分，大小的估計與傳輸編碼一致，內文依記錄的字元集解碼正確。
/// 這證明部分編號與角色和實際下載的內容相符。樣本都是虛構的內容。
/// </summary>
public sealed class MimeDovecotTests(DovecotFixture fixture)
{
    private static readonly Encoding Big5 = CodePagesEncodingProvider.Instance.GetEncoding("big5")!;
    private static readonly Encoding Gb18030 = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    public static TheoryData<string> SampleNames => [.. Samples().Keys];

    [Theory]
    [MemberData(nameof(SampleNames))]
    public async Task Real_body_structure_maps_to_the_parts_derived_from_the_mime_and_each_part_downloads_its_own_content(string name)
    {
        (string raw, string expected) = Samples()[name];
        byte[] bytes = Encoding.UTF8.GetBytes(raw.ReplaceLineEndings("\r\n"));
        MimeMessage source = MimeMessage.Load(new MemoryStream(bytes), _cancellationToken);
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", [new TestMessage(source, MessageFlags.None, new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero))], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        FetchResult<FullMessageSummary> fetched = await session.FetchSummariesAsync(new UidRange(1, 1), _cancellationToken);
        FullMessageSummary summary = Assert.Single(fetched.Items);

        MessageMapping mapping = IncomingMessageMapper.Map(summary);

        var lines = new List<string>
        {
            $"subject: {mapping.Message.Subject}",
            $"from: {string.Join(", ", mapping.Message.Addresses.From.Select(a => a.DisplayName is null ? a.Address : $"{a.DisplayName} <{a.Address}>"))}",
        };
        lines.AddRange(mapping.Message.Parts.Select(Describe));
        var decoder = new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance);
        foreach (MessagePart part in mapping.Message.Parts)
        {
            using var downloaded = new MemoryStream();
            await session.DownloadAsync(summary.Uid, part.Section, downloaded, null, _cancellationToken);
            byte[] encoded = downloaded.ToArray();
            Assert.Equal(EncodedContent(source, part.Section), encoded);

            string? transferEncoding = Find(summary.Body!, part.Section).ContentTransferEncoding;
            bool base64 = string.Equals(transferEncoding?.Trim(), "base64", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(base64 ? encoded.Length * 3L / 4 : encoded.Length, part.Size);

            if (part.Role == PartRole.Body)
            {
                using Stream decoding = TransferDecoding.Open(new MemoryStream(encoded), transferEncoding);
                using var content = new MemoryStream();
                await decoding.CopyToAsync(content, _cancellationToken);
                DecodedText text = decoder.Decode(content.ToArray(), part.Charset, new MessageId(1), part.Section);
                lines.Add($"body {part.Section} {text.Charset} {text.Decision}: {MessageSnippet.FromBody([new DecodedBodyPart(part.ContentType, text.Text)])}");
            }
        }

        lines.AddRange(mapping.Problems.Select(p => $"problem: {p.Issue} {p.Section} {p.Detail}".TrimEnd()));
        Assert.Equal(expected.ReplaceLineEndings("\n"), string.Join("\n", lines));
    }

    private static Dictionary<string, (string Raw, string Expected)> Samples()
    {
        string html = "<html><head><title>內部標題</title></head><body><p>請在<b>週五</b>前確認&nbsp;附件中的數字。</p><img src=\"cid:chart@example.com\"></body></html>";
        string big5AsLatin1 = Windows1252.GetString(Big5.GetBytes("季度報告"));
        return new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["nested"] = (
                $"""
                From: {Word(Encoding.UTF8, "utf-8", "王小明")} <xiaoming.wang@example.com>
                Subject: {Word(Encoding.UTF8, "utf-8", "季度報告與附件")}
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

                {Base64(Encoding.UTF8.GetBytes(html))}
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

                """,
                """
                subject: 季度報告與附件
                from: 王小明 <xiaoming.wang@example.com>
                1.1 text/plain Other charset=utf-8
                1.2.1 text/html Body charset=utf-8
                1.2.2 image/png Inline cid=chart@example.com
                2 application/pdf Attachment file=季度報告.pdf
                body 1.2.1 utf-8 Declared: 請在週五前確認 附件中的數字。
                """),
            ["big5"] = (
                $"""
                From: {Word(Big5, "big5", "李小華")} <xiaohua.li@example.org>
                Subject: {Word(Big5, "big5", "週五午餐聚會")}
                Message-ID: <big5-1@example.org>
                MIME-Version: 1.0
                Content-Type: multipart/mixed; boundary="b"

                --b
                Content-Type: text/plain; charset=big5
                Content-Transfer-Encoding: base64

                {Base64(Big5.GetBytes("會議改到下午三點，地點不變。"))}
                --b
                Content-Type: application/octet-stream; name="{Word(Big5, "big5", "菜單.txt")}"
                Content-Transfer-Encoding: base64

                AAAA
                --b--

                """,
                """
                subject: 週五午餐聚會
                from: 李小華 <xiaohua.li@example.org>
                1 text/plain Body charset=big5
                2 application/octet-stream Attachment file=菜單.txt
                body 1 big5 Declared: 會議改到下午三點，地點不變。
                """),
            ["gb18030"] = (
                $"""
                From: {Word(Gb18030, "gb2312", "张三")} <san.zhang@example.net>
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

                """,
                """
                subject: 专案启动会议纪录
                from: 张三 <san.zhang@example.net>
                1 text/html Body charset=gb18030
                2 application/msword Attachment file=会议纪录.doc
                body 1 gb18030 Declared: 这份草稿还需要法务部门审阅。
                """),
            ["rfc2231"] = (
                $"""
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
                --b
                Content-Type: application/octet-stream
                Content-Disposition: attachment; filename*=x-unknown''{Percent(Encoding.UTF8, "季度.bin")}
                Content-Transfer-Encoding: base64

                AAAA
                --b--

                """,
                """
                subject: Files
                from: alice@example.com
                1 text/plain Body charset=windows-1252
                2 application/pdf Attachment file=專案啟動會議紀錄.pdf
                3 application/vnd.ms-excel Attachment file=季度預算.xls
                4 application/octet-stream Attachment file=季度.bin
                body 1 windows-1252 Declared: See the attached files.
                """),
            ["single-attachment"] = (
                """
                From: alice@example.com
                Subject: Scan
                MIME-Version: 1.0
                Content-Type: application/pdf; name="scan.pdf"
                Content-Disposition: attachment; filename="scan.pdf"
                Content-Transfer-Encoding: base64

                JVBERi0xLjQK

                """,
                """
                subject: Scan
                from: alice@example.com
                1 application/pdf Attachment file=scan.pdf
                """),
            ["html-only"] = (
                $"""
                From: carol@example.net
                Subject: Itinerary
                MIME-Version: 1.0
                Content-Type: text/html; charset=UTF-8
                Content-Transfer-Encoding: quoted-printable

                {QuotedPrintable(Encoding.UTF8, "<h1>出差行程確認</h1><p>班機 &amp; 飯店已訂好。</p><script>alert('x')</script>")}

                """,
                """
                subject: Itinerary
                from: carol@example.net
                1 text/html Body charset=utf-8
                body 1 utf-8 Declared: 出差行程確認 班機 & 飯店已訂好。
                """),
            ["forwarded"] = (
                $"""
                From: bob@example.org
                Subject: Fwd: Inner
                MIME-Version: 1.0
                Content-Type: multipart/mixed; boundary="outer"

                --outer
                Content-Type: text/plain; charset=utf-8
                Content-Transfer-Encoding: 8bit

                請參考轉寄的郵件。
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

                """,
                """
                subject: Fwd: Inner
                from: bob@example.org
                1 text/plain Body charset=utf-8
                2 message/rfc822 Attachment
                body 1 utf-8 Declared: 請參考轉寄的郵件。
                """),
            ["charsets"] = (
                $"""
                From: alice@example.com
                Subject: Charsets
                MIME-Version: 1.0
                Content-Type: multipart/mixed; boundary="b"

                --b
                Content-Type: text/plain; charset=big5
                Content-Transfer-Encoding: base64

                {Base64(Encoding.UTF8.GetBytes("宣告是 Big5，實際是 UTF-8。"))}
                --b
                Content-Type: text/plain; charset=iso-8859-1
                Content-Transfer-Encoding: base64

                {Base64(Big5.GetBytes("季度報告"))}
                --b
                Content-Type: text/plain; charset=x-no-such-charset
                Content-Transfer-Encoding: base64

                {Base64(Encoding.UTF8.GetBytes("不存在的字元集"))}
                --b--

                """,
                $"""
                subject: Charsets
                from: alice@example.com
                1 text/plain Body charset=big5
                2 text/plain Body charset=windows-1252
                3 text/plain Body charset=x-no-such-charset
                body 1 utf-8 Utf8DespiteDeclaration: 宣告是 Big5，實際是 UTF-8。
                body 2 windows-1252 Declared: {big5AsLatin1}
                body 3 utf-8 UnrecognizedAsUtf8: 不存在的字元集
                problem: UnrecognizedCharset 3 x-no-such-charset
                """),
            ["related-start"] = (
                """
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

                """,
                """
                subject: Start
                from: alice@example.com
                1 image/png Inline cid=logo@example.com
                2 text/html Body charset=utf-8 cid=root@example.com
                body 2 utf-8 Declared: Root
                """),
        };
    }

    private static string Describe(MessagePart part)
    {
        var line = new StringBuilder($"{part.Section} {part.ContentType} {part.Role}");
        line.Append(part.Charset is null ? string.Empty : $" charset={part.Charset}");
        line.Append(part.FileName is null ? string.Empty : $" file={part.FileName}");
        line.Append(part.ContentId is null ? string.Empty : $" cid={part.ContentId}");
        return line.ToString();
    }

    /// <summary>MIME 中依 IMAP 編號規則位於 <paramref name="section"/> 的部分，在郵件中的原始位元組（尚未解除傳輸編碼）。</summary>
    private static byte[] EncodedContent(MimeMessage message, string section)
    {
        MimeEntity entity = message.Body ?? throw new InvalidOperationException("The sample has no body.");
        if (entity is Multipart)
        {
            foreach (string number in section.Split('.'))
            {
                entity = ((Multipart)entity)[int.Parse(number, CultureInfo.InvariantCulture) - 1];
            }
        }

        using var content = new MemoryStream();
        switch (entity)
        {
            case MimePart { Content.Stream: { } stream }:
                stream.Position = 0;
                stream.CopyTo(content);
                break;
            case MimeKit.MessagePart { Message: { } inner }:
                content.Write(MimeBytes.Of(inner));
                break;
            default:
                throw new InvalidOperationException($"Part {section} has no content of its own.");
        }

        return content.ToArray();
    }

    private static BodyStructurePart Find(BodyStructurePart part, string section) =>
        FindOrNull(part, section) ?? throw new InvalidOperationException($"The structure has no part {section}.");

    private static BodyStructurePart? FindOrNull(BodyStructurePart part, string section) =>
        part.PartSpecifier == section ? part : part.Children.Select(child => FindOrNull(child, section)).FirstOrDefault(found => found is not null);

    private static string Word(Encoding encoding, string charset, string text) =>
        $"=?{charset}?B?{Convert.ToBase64String(encoding.GetBytes(text))}?=";

    private static string Base64(byte[] bytes) => Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);

    private static string QuotedPrintable(Encoding encoding, string text)
    {
        var builder = new StringBuilder();
        int line = 0;
        foreach (byte b in encoding.GetBytes(text))
        {
            string piece = b is >= 33 and <= 126 and not (byte)'=' || b == ' '
                ? ((char)b).ToString()
                : "=" + b.ToString("X2", CultureInfo.InvariantCulture);
            if (line + piece.Length > 73)
            {
                builder.Append("=\r\n");
                line = 0;
            }

            builder.Append(piece);
            line += piece.Length;
        }

        return builder.ToString();
    }

    private static string Percent(Encoding encoding, string text) =>
        string.Concat(encoding.GetBytes(text).Select(b => b < 0x80 && (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'.' or (byte)'-' or (byte)'_')
            ? ((char)b).ToString()
            : "%" + b.ToString("X2", CultureInfo.InvariantCulture)));
}
