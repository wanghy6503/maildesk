using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// EML 檔的解析：與同步相同的 MIME 部分編號與角色、解除傳輸編碼後的內容、原始內容的雜湊，以及認不出郵件時不解析。
/// </summary>
public sealed class MessageFileParserTests
{
    [Fact]
    public void A_single_part_message_is_part_one_with_its_decoded_content_and_headers()
    {
        byte[] raw = Encoding.UTF8.GetBytes(Eml.Plain("plain@example.com", body: "Caf=C3=A9 =E2=80=94 notes"));

        ParsedMessageFile parsed = Assert.IsType<ParsedMessageFile>(MessageFileParser.Parse(raw));

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(raw)), parsed.RawHash);
        Assert.Equal(raw, parsed.Raw.ToArray());
        MessagePart part = Assert.Single(parsed.Message.Parts);
        Assert.Equal(("1", "text/plain", PartRole.Body, "utf-8", "quoted-printable"), (part.Section, part.ContentType, part.Role, part.Charset, part.TransferEncoding));
        Assert.Equal("Café — notes", Encoding.UTF8.GetString(parsed.Contents["1"]));
        Assert.Equal("plain@example.com", parsed.Message.MessageIdHeader);
        Assert.Equal("Quarterly report", parsed.Message.Subject);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), parsed.Message.Date);
        Assert.Null(parsed.Message.ReceivedAt);
        Assert.Equal(raw.Length, parsed.Message.Size);
        Assert.Equal("alice@example.com", Assert.Single(parsed.Message.Addresses.From).Address);
        Assert.Equal("Bob", Assert.Single(parsed.Message.Addresses.To).DisplayName);
        Assert.Empty(parsed.Problems);
    }

    [Fact]
    public void Nested_multiparts_are_numbered_like_imap_and_classified_like_synchronization()
    {
        ParsedMessageFile parsed = Assert.IsType<ParsedMessageFile>(MessageFileParser.Parse(Encoding.UTF8.GetBytes(Eml.Rich("rich@example.com"))));

        Assert.Equal(
            [
                ("1.1", "text/plain", PartRole.Other),
                ("1.2.1", "text/html", PartRole.Body),
                ("1.2.2", "image/png", PartRole.Inline),
                ("2", "application/pdf", PartRole.Attachment),
            ],
            parsed.Message.Parts.Select(part => (part.Section, part.ContentType, part.Role)));
        Assert.Equal("logo@example.com", parsed.Message.Parts[2].ContentId);
        Assert.Equal("report.pdf", parsed.Message.Parts[3].FileName);
        Assert.Equal(Eml.Png, parsed.Contents["1.2.2"]);
        Assert.Equal(Eml.Pdf, parsed.Contents["2"]);
        Assert.Contains("cid:logo@example.com", Encoding.UTF8.GetString(parsed.Contents["1.2.1"]), StringComparison.Ordinal);
    }

    [Fact]
    public void An_attached_message_is_one_attachment_whose_content_is_the_whole_message()
    {
        string inner = Eml.Plain("inner@example.com", subject: "Inner");
        string raw = Eml.Lines(
        [
            "From: alice@example.com",
            "Subject: Forwarded",
            "Message-ID: <outer@example.com>",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"b\"",
            string.Empty,
            "--b",
            "Content-Type: text/plain",
            string.Empty,
            "See the attached message.",
            "--b",
            "Content-Type: message/rfc822",
            "Content-Disposition: attachment; filename=\"inner.eml\"",
            string.Empty,
            inner,
            "--b--",
            string.Empty,
        ]);

        ParsedMessageFile parsed = Assert.IsType<ParsedMessageFile>(MessageFileParser.Parse(Encoding.UTF8.GetBytes(raw)));

        Assert.Equal([("1", PartRole.Body), ("2", PartRole.Attachment)], parsed.Message.Parts.Select(part => (part.Section, part.Role)));
        Assert.Equal("inner.eml", parsed.Message.Parts[1].FileName);
        Assert.Contains("Subject: Inner", Encoding.UTF8.GetString(parsed.Contents["2"]), StringComparison.Ordinal);
    }

    [Fact]
    public void Group_members_are_addresses_and_a_missing_date_is_no_date()
    {
        string raw = Eml.Lines(
        [
            "From: alice@example.com",
            "To: Team: carol@example.com, dave@example.net;",
            "Subject: No date",
            string.Empty,
            "Body",
        ]);

        ParsedMessageFile parsed = Assert.IsType<ParsedMessageFile>(MessageFileParser.Parse(Encoding.ASCII.GetBytes(raw)));

        Assert.Null(parsed.Message.Date);
        Assert.Null(parsed.Message.MessageIdHeader);
        Assert.Equal(["carol@example.com", "dave@example.net"], parsed.Message.Addresses.To.Select(address => address.Address));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Just a note without any mail header.\r\nSecond line.")]
    [InlineData("name: value\r\nother: thing\r\n\r\nbody")]
    public void Content_without_any_mail_header_is_not_a_message(string text) =>
        Assert.Null(MessageFileParser.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Binary_content_is_not_a_message()
    {
        byte[] binary = new byte[4096];
        new Random(7).NextBytes(binary);
        binary[0] = 0x89;

        Assert.Null(MessageFileParser.Parse(binary));
    }

    [Fact]
    public void Content_over_the_size_limit_is_refused_before_parsing() =>
        Assert.Throws<ArgumentException>(() => MessageFileParser.Parse(new byte[MessageFileParser.MaxSize + 1]));

    [Fact]
    public async Task Reading_a_file_reports_missing_too_large_and_complete_content()
    {
        string root = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string small = Path.Combine(root, "small.eml");
            await File.WriteAllBytesAsync(small, [1, 2, 3], TestContext.Current.CancellationToken);
            string large = Path.Combine(root, "large.eml");
            await using (var stream = new FileStream(large, FileMode.CreateNew))
            {
                stream.SetLength(MessageFileParser.MaxSize + 1);
            }

            MessageFileRead read = await MessageFileReader.ReadAsync(small, TestContext.Current.CancellationToken);
            Assert.Equal(MessageFileReadOutcome.Read, read.Outcome);
            Assert.Equal([1, 2, 3], read.Content.ToArray());
            Assert.Equal(MessageFileReadOutcome.TooLarge, (await MessageFileReader.ReadAsync(large, TestContext.Current.CancellationToken)).Outcome);
            Assert.Equal(MessageFileReadOutcome.NotFound, (await MessageFileReader.ReadAsync(Path.Combine(root, "missing.eml"), TestContext.Current.CancellationToken)).Outcome);
            Assert.Equal(MessageFileReadOutcome.NotFound, (await MessageFileReader.ReadAsync(Path.Combine(root, "no", "dir.eml"), TestContext.Current.CancellationToken)).Outcome);

            // 讀完之後檔案已經關閉，可以立即刪除
            File.Delete(small);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
