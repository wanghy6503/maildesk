using System.Net;
using System.Text;
using MailKit.Net.Imap;
using MimeKit;
using MimeKit.Utils;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// MailDesk 依賴的 MimeKit 5 行為：解析後逐位元組重新序列化、multipart/alternative 加 related 加 mixed 的組裝、
/// 繁體中文標頭的編碼、Message-ID 與 Date 的產生，以及套件與組件的變化。
/// </summary>
public sealed class MimeKitTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public void Parsed_message_reserializes_byte_for_byte_including_unusual_formatting()
    {
        string big5Subject = Convert.ToBase64String(Encoding.GetEncoding("big5").GetBytes("季度報告"));
        byte[] raw = Encoding.UTF8.GetBytes(
            "from:   \"王小明\" <xiaoming.wang@example.com>\r\n"
            + "To: bob@example.org,\r\n\t carol@example.net\r\n"
            + $"Subject: =?big5?b?{big5Subject}?=\r\n"
            + "X-Custom:value-without-space   \r\n"
            + "MIME-Version: 1.0\r\n"
            + "Content-Type: multipart/mixed; boundary=\"outer\"\r\n"
            + "\r\n"
            + "This is the preamble.\r\n"
            + "--outer\r\n"
            + "Content-Type: text/plain; charset=utf-8\r\n"
            + "Content-Transfer-Encoding: 8bit\r\n"
            + "\r\n"
            + "第一行\r\n"
            + "--outer--\r\n"
            + "This is the epilogue.\r\n");

        MimeMessage message = MimeMessage.Load(new MemoryStream(raw), _cancellationToken);

        Assert.Equal(raw, MimeBytes.Of(message));
        Assert.Equal("季度報告", message.Subject);
    }

    [Fact]
    public void Truncated_message_without_the_closing_boundary_round_trips_too()
    {
        byte[] raw = Encoding.ASCII.GetBytes(
            "From: alice@example.com\r\n"
            + "Content-Type: multipart/mixed; boundary=\"cut\"\r\n"
            + "\r\n"
            + "--cut\r\n"
            + "Content-Type: text/plain\r\n"
            + "\r\n"
            + "The connection was lost here");

        Assert.Equal(raw, MimeBytes.Of(MimeMessage.Load(new MemoryStream(raw), _cancellationToken)));
    }

    [Fact]
    public void Line_endings_follow_the_format_options_so_exact_round_trip_needs_the_input_line_ending()
    {
        byte[] lf = Encoding.ASCII.GetBytes("From: alice@example.com\nSubject: Unix line endings\n\nBody\n");
        MimeMessage message = MimeMessage.Load(new MemoryStream(lf), _cancellationToken);
        FormatOptions unix = FormatOptions.Default.Clone();
        unix.NewLineFormat = NewLineFormat.Unix;
        using var asUnix = new MemoryStream();
        message.WriteTo(unix, asUnix, _cancellationToken);

        Assert.Equal(lf, asUnix.ToArray());
        Assert.Equal(Encoding.ASCII.GetBytes("From: alice@example.com\r\nSubject: Unix line endings\r\n\r\nBody\r\n"), MimeBytes.Of(message));
    }

    [Fact]
    public void Body_builder_nests_alternative_and_related_inside_mixed_with_an_inline_image_and_a_unicode_attachment()
    {
        var builder = new BodyBuilder { TextBody = "純文字版本", HtmlBody = "<p>HTML 版本 <img src=\"cid:logo\"></p>" };
        MimeEntity image = builder.LinkedResources.Add("logo.png", [1, 2, 3], ContentType.Parse("image/png"));
        image.ContentId = "logo@example.com";
        builder.Attachments.Add("季度報告.pdf", [4, 5, 6], ContentType.Parse("application/pdf"));

        MimeEntity body = builder.ToMessageBody();

        Multipart mixed = Assert.IsType<Multipart>(body);
        Assert.Equal("multipart/mixed", mixed.ContentType.MimeType);
        MultipartAlternative alternative = Assert.IsType<MultipartAlternative>(mixed[0]);
        Assert.Equal("text/plain", alternative[0].ContentType.MimeType);
        MultipartRelated related = Assert.IsType<MultipartRelated>(alternative[1]);
        Assert.Equal(["text/html", "image/png"], related.Select(e => e.ContentType.MimeType));
        MimePart attachment = Assert.IsType<MimePart>(mixed[1]);
        Assert.Equal("季度報告.pdf", attachment.FileName);
        Assert.Equal("logo@example.com", related[1].ContentId);
    }

    [Fact]
    public void Unicode_file_names_use_rfc2231_and_rfc2047_must_be_chosen_on_the_parameter_itself()
    {
        var attachment = new MimePart("application", "pdf") { FileName = "季度報告.pdf", Content = new MimeContent(new MemoryStream([1])) };
        FormatOptions rfc2047 = FormatOptions.Default.Clone();
        rfc2047.ParameterEncodingMethod = ParameterEncodingMethod.Rfc2047;

        string standard = HeaderText(attachment, FormatOptions.Default);

        // 標頭在設定值的當下就以預設選項編碼完成，之後寫出時的 FormatOptions 不會重新編碼
        string ignored = HeaderText(attachment, rfc2047);
        attachment.ContentDisposition!.Parameters.First(p => p.Name == "filename").EncodingMethod = ParameterEncodingMethod.Rfc2047;
        attachment.ContentType.Parameters.First(p => p.Name == "name").EncodingMethod = ParameterEncodingMethod.Rfc2047;
        string legacy = HeaderText(attachment, FormatOptions.Default);

        Assert.Contains("filename*=utf-8''%E5%AD%A3%E5%BA%A6%E5%A0%B1%E5%91%8A.pdf", standard, StringComparison.Ordinal);
        Assert.Equal(standard, ignored);
        Assert.Contains("Content-Type: application/pdf; name=\"=?utf-8?b?5a2j5bqm5aCx5ZGKLnBkZg==?=\"", legacy, StringComparison.Ordinal);

        // 較長的 filename 會被拆成兩個 encoded-word 並在引號內折行；MimeKit 解析回來仍是原本的檔名
        Assert.Contains("filename=\"=?utf-8?b?5a2j5bqm5aCx5ZGKLnBk?=\r\n\t=?utf-8?q?f?=\"", legacy, StringComparison.Ordinal);
        Assert.Equal("季度報告.pdf", MimeEntity.Load(new MemoryStream(Encoding.ASCII.GetBytes(legacy)), _cancellationToken).ContentDisposition?.FileName);
    }

    [Fact]
    public void Traditional_chinese_display_names_and_subjects_are_encoded_as_utf8_base64_words_and_decode_back()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("王小明", "xiaoming.wang@example.com"));
        message.To.Add(new MailboxAddress("李小華 (業務部)", "xiaohua.li@example.org"));
        message.Subject = "季度報告草稿：請於週五前回覆";
        message.Body = new TextPart("plain") { Text = "內容" };

        string headers = Encoding.ASCII.GetString(MimeBytes.Of(message)).Split("\r\n\r\n")[0];
        MimeMessage parsed = MimeMessage.Load(new MemoryStream(MimeBytes.Of(message)), _cancellationToken);

        Assert.Contains("From: =?utf-8?b?546L5bCP5piO?= <xiaoming.wang@example.com>", headers, StringComparison.Ordinal);
        Assert.Contains("Subject: =?utf-8?b?", headers, StringComparison.Ordinal);
        Assert.True(headers.All(char.IsAscii));
        Assert.Equal("季度報告草稿：請於週五前回覆", parsed.Subject);
        Assert.Equal("李小華 (業務部)", parsed.To.Mailboxes.Single().Name);
    }

    [Fact]
    public void New_message_gets_a_date_and_a_message_id_with_the_local_host_name_at_construction()
    {
        var message = new MimeMessage();

        // Message-ID 預設使用本機主機名稱，會洩漏電腦名稱；寄送前必須以寄件者網域重新產生
        Assert.EndsWith("@" + Dns.GetHostName(), message.MessageId, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(DateTimeOffset.MinValue, message.Date);
        Assert.Equal(MimeBytes.Of(message), MimeBytes.Of(message));

        string generated = MimeUtils.GenerateMessageId("example.com");
        Assert.EndsWith("@example.com", generated, StringComparison.Ordinal);
        Assert.DoesNotContain('<', generated);
        message.MessageId = generated;
        Assert.Contains($"Message-Id: <{generated}>", Encoding.ASCII.GetString(MimeBytes.Of(message)), StringComparison.Ordinal);
    }

    [Fact]
    public void Mimekit_core_is_the_assembly_and_neither_library_references_bouncy_castle()
    {
        Assert.Equal("MimeKit.Core", typeof(MimeMessage).Assembly.GetName().Name);
        Assert.Equal(new Version(5, 0, 0, 0), typeof(MimeMessage).Assembly.GetName().Version);
        Assert.Contains(typeof(ImapClient).Assembly.GetReferencedAssemblies(), a => a.Name == "MimeKit.Core");
        Assert.DoesNotContain(typeof(ImapClient).Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("BouncyCastle", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(MimeMessage).Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("BouncyCastle", StringComparison.OrdinalIgnoreCase));

        // 新的解析器取代了舊的，舊版改名保留；MimeParser 不再繼承 MimeReader
        Assert.Equal(typeof(object), typeof(MimeParser).BaseType);
        Assert.NotNull(typeof(MimeMessage).Assembly.GetType("MimeKit.LegacyMimeParser"));
    }

    private string HeaderText(MimePart part, FormatOptions options)
    {
        using var stream = new MemoryStream();
        part.WriteTo(options, stream, _cancellationToken);
        return Encoding.ASCII.GetString(stream.ToArray());
    }
}
