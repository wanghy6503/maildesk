using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Mime.Composing.AssemblyTesting;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>
/// 組裝的行為：密件副本只在信封與草稿副本中、多附件與中文檔名讀回來不變、規範形式、信封與不合法的輸入。
/// </summary>
public sealed class MessageAssemblerTests : IDisposable
{
    private const string LongChineseFileName = "第三季度營運報告與財務分析附錄（含各部門預算明細及年度比較）.xlsx";

    private readonly AssemblyFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Submission_snapshot_has_no_bcc_header_and_no_trace_of_the_blind_copy_address()
    {
        AssembledMessage assembled = _fixture.Assembler.Assemble(Reply(), AssemblyFixture.Token);

        string text = Encoding.ASCII.GetString(assembled.Bytes);
        Assert.DoesNotContain("hidden@example.net", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\r\nBcc:", text, StringComparison.OrdinalIgnoreCase);
        Assert.False(text.StartsWith("Bcc:", StringComparison.OrdinalIgnoreCase));
        using MimeMessage parsed = Parse(assembled.Bytes);
        Assert.Empty(parsed.Bcc);
        Assert.DoesNotContain(parsed.BodyParts.OfType<TextPart>(), part => part.Text.Contains("hidden@example.net", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Envelope_has_every_recipient_including_the_blind_copy_once_regardless_of_case()
    {
        MessageAssembly message = Reply() with
        {
            Recipients = new DraftAddresses(
                [new EmailAddress("李小華", "xiaohua.li@example.org"), new EmailAddress(null, "bob@example.org")],
                [new EmailAddress(null, "Bob@Example.org"), new EmailAddress(null, "carol@example.net")],
                [new EmailAddress(null, "hidden@example.net"), new EmailAddress(null, "CAROL@example.net")]),
        };

        SubmissionEnvelope envelope = _fixture.Assembler.Assemble(message, AssemblyFixture.Token).Envelope!;

        Assert.Equal("xiaoming.wang@example.com", envelope.From);
        Assert.Equal(["xiaohua.li@example.org", "bob@example.org", "carol@example.net", "hidden@example.net"], envelope.Recipients);
    }

    [Fact]
    public void Draft_copy_keeps_the_bcc_header_has_the_revision_and_no_envelope()
    {
        AssembledMessage assembled = _fixture.Assembler.Assemble(Reply() with { Purpose = MessageAssemblyPurpose.DraftCopy, DraftRevision = 12 }, AssemblyFixture.Token);

        using MimeMessage parsed = Parse(assembled.Bytes);
        MailboxAddress bcc = Assert.Single(parsed.Bcc.Mailboxes);
        Assert.Equal("hidden@example.net", bcc.Address);
        Assert.Equal("密件收件者", bcc.Name);
        Assert.Equal("12", parsed.Headers[MessageAssembler.DraftRevisionHeader]);
        Assert.Null(assembled.Envelope);
    }

    [Fact]
    public void Submission_snapshot_has_no_draft_revision_user_agent_mailer_or_machine_name()
    {
        byte[] bytes = _fixture.Assemble(Reply());

        string headers = Headers(bytes);
        Assert.DoesNotContain(MessageAssembler.DraftRevisionHeader, headers, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("User-Agent", headers, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("X-Mailer", headers, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, Encoding.ASCII.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            ["From", "Reply-To", "To", "Cc", "Subject", "Date", "Message-Id", "In-Reply-To", "References", "MIME-Version"],
            [.. Parse(bytes).Headers.Select(header => header.Field)]);
    }

    [Fact]
    public void Headers_carry_the_frozen_date_with_its_offset_and_the_given_message_id_and_references()
    {
        byte[] bytes = _fixture.Assemble(Reply());

        using MimeMessage parsed = Parse(bytes);
        Assert.Contains("\r\nDate: Sat, 05 Dec 2026 09:30:00 +0800\r\n", Headers(bytes), StringComparison.Ordinal);
        Assert.Equal(AssemblyFixture.FrozenAt, parsed.Date);
        Assert.Equal("abcdefghijklmnopqrstuvwxyz@example.com", parsed.MessageId);
        Assert.Equal("source1@example.org", parsed.InReplyTo);
        Assert.Equal(["root@example.org", "source1@example.org"], parsed.References);
        Assert.Equal("replies@example.com", Assert.Single(parsed.ReplyTo.Mailboxes).Address);
    }

    [Fact]
    public void Message_without_reply_to_in_reply_to_or_cc_omits_those_headers()
    {
        MessageAssembly message = Reply() with
        {
            From = new MessageSender(string.Empty, "me@example.com"),
            Recipients = new DraftAddresses([new EmailAddress(null, "bob@example.org")], [], []),
            InReplyTo = null,
            References = [],
        };

        byte[] bytes = _fixture.Assemble(message);

        Assert.Equal(["From", "To", "Subject", "Date", "Message-Id", "MIME-Version"], [.. Parse(bytes).Headers.Select(header => header.Field)]);
        Assert.StartsWith("From: me@example.com\r\n", Encoding.ASCII.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Many_attachments_two_inline_images_and_long_chinese_names_read_back_unchanged()
    {
        byte[] spreadsheet = Bytes(5000, 3);
        byte[] archive = Bytes(70000, 7);
        byte[] photo = Bytes(1200, 11);
        string subject = "Re: 關於第三季度營運報告的財務分析與各部門預算明細的最終確認事項";
        MessageAssembly message = Reply() with
        {
            From = new MessageSender("營運管理部 王小明", "xiaoming.wang@example.com"),
            Subject = subject,
            Html = "<div dir=\"auto\"><img src=\"cid:first@example.com\"><img src=\"cid:%3Csecond@example.com%3E\"></div>",
            Attachments =
            [
                new AssemblyAttachment(LongChineseFileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", await _fixture.StoreAsync(spreadsheet)),
                new AssemblyAttachment("第一張.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "first@example.com" },
                new AssemblyAttachment("備份資料.zip", "application/zip", await _fixture.StoreAsync(archive)),
                new AssemblyAttachment("沒有參照.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "unreferenced@example.com" },
                new AssemblyAttachment("現場照片.jpg", "image/jpeg", await _fixture.StoreAsync(photo)),
                new AssemblyAttachment("第二張.jpg", "image/jpeg", await _fixture.StoreAsync(photo)) { ContentId = "<second@example.com>" },
            ],
        };

        byte[] bytes = _fixture.Assemble(message);

        using MimeMessage parsed = Parse(bytes);
        Assert.Equal(subject, parsed.Subject);
        Assert.Equal("營運管理部 王小明", Assert.Single(parsed.From.Mailboxes).Name);
        Assert.Equal("李小華", parsed.To.Mailboxes.First().Name);
        Assert.Equal(
            "multipart/mixed(multipart/alternative(text/plain,multipart/related(text/html,image/png,image/jpeg)),"
            + "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet,application/zip,image/jpeg)",
            Structure(parsed.Body));
        MimePart[] parts = [.. parsed.BodyParts.OfType<MimePart>().Where(part => part is not TextPart)];
        Assert.Equal(
            [
                ("第一張.png", "first@example.com", Hash(Png)),
                ("第二張.jpg", "second@example.com", Hash(photo)),
                (LongChineseFileName, null, Hash(spreadsheet)),
                ("備份資料.zip", null, Hash(archive)),
                ("現場照片.jpg", null, Hash(photo)),
            ],
            parts.Select(part => (part.FileName, part.ContentId, Hash(Decoded(part)))));
        Assert.All(parts, part => Assert.Equal(part.ContentDisposition!.FileName, part.ContentType.Name));
        Assert.DoesNotContain(parts, part => part.FileName == "沒有參照.png");
        Assert.DoesNotContain("unreferenced@example.com", Encoding.ASCII.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_chinese_file_name_is_folded_as_rfc2231_continuations_and_as_rfc2047_words()
    {
        Assert.True(Encoding.UTF8.GetByteCount(LongChineseFileName) > 75);
        MessageAssembly message = Reply() with
        {
            Attachments = [new AssemblyAttachment(LongChineseFileName, "application/octet-stream", await _fixture.StoreAsync(Pdf))],
        };

        string text = Encoding.ASCII.GetString(_fixture.Assemble(message));

        Assert.Contains("filename*0*=utf-8''", text, StringComparison.Ordinal);
        Assert.Contains("filename*1*=", text, StringComparison.Ordinal);
        Assert.Contains("name=\"=?utf-8?b?", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_assembled_message_is_canonical()
    {
        MessageAssembly message = Reply() with
        {
            Subject = new string('長', 200),
            Text = string.Join("\r\n", Enumerable.Repeat(new string('x', 1500), 3)) + "\rtrailing   ",
            Html = "<div>" + new string('字', 2000) + "</div>\n.\nFrom here",
            References = [.. Enumerable.Range(1, 50).Select(index => $"reference-{index}-{new string('r', 40)}@example.org")],
        };

        byte[] bytes = _fixture.Assemble(message);

        Assert.True(CanonicalMime.IsCanonical(bytes, out string? problem, AssemblyFixture.Token), problem);
        Assert.All(Lines(bytes), line => Assert.True(line.Length <= 78, line));
        Assert.All(bytes, value => Assert.InRange(value, (byte)1, (byte)127));
        using MimeMessage parsed = Parse(bytes);
        Assert.All(parsed.BodyParts.OfType<TextPart>(), part =>
        {
            Assert.Equal(ContentEncoding.QuotedPrintable, part.ContentTransferEncoding);
            Assert.Equal("utf-8", part.ContentType.Charset);
        });
        Assert.Equal(new string('長', 200), parsed.Subject);
    }

    [Fact]
    public void Text_line_breaks_are_crlf_whatever_the_input_uses()
    {
        using MimeMessage parsed = Parse(_fixture.Assemble(Reply(DraftFormat.Plain) with { Text = "一\n二\r\n三\r四" }));

        Assert.Equal("一\r\n二\r\n三\r\n四\r\n", Assert.IsType<TextPart>(parsed.Body).Text);
    }

    [Fact]
    public async Task Plain_text_message_with_an_attachment_is_text_in_a_mixed_part_and_ignores_inline_images()
    {
        MessageAssembly message = Reply(DraftFormat.Plain) with
        {
            Attachments =
            [
                new AssemblyAttachment("report.pdf", "application/pdf", await _fixture.StoreAsync(Pdf)),
                new AssemblyAttachment("logo.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "logo@example.com" },
            ],
        };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        Assert.Equal("multipart/mixed(text/plain,application/pdf)", Structure(parsed.Body));
    }

    [Fact]
    public async Task Forwarded_message_attachment_decodes_to_the_original_bytes()
    {
        byte[] original = OriginalMessage();
        MessageAssembly message = Reply() with
        {
            Attachments = [new AssemblyAttachment("行事曆.eml", "message/rfc822", await _fixture.StoreAsync(original))],
        };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        MimePart part = Assert.Single(parsed.BodyParts.OfType<MimePart>(), part => part.ContentType.IsMimeType("message", "rfc822"));
        Assert.Equal("行事曆.eml", part.FileName);
        Assert.Equal(original, Decoded(part));
    }

    [Fact]
    public void Attachment_content_can_come_from_a_stream_and_unknown_content_types_become_octet_stream()
    {
        MessageAssembly message = Reply() with
        {
            Attachments = [new AssemblyAttachment("data.bin", "not a type", AttachmentContent.FromBytes(Pdf))],
        };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        MimePart part = parsed.Attachments.OfType<MimePart>().Single();
        Assert.Equal("application/octet-stream", part.ContentType.MimeType);
        Assert.Equal(Pdf, Decoded(part));
    }

    [Fact]
    public void Missing_attachment_content_fails_with_its_reason()
    {
        MessageAssembly message = Reply() with
        {
            Attachments = [new AssemblyAttachment("gone.pdf", "application/pdf", AttachmentContent.FromStore(ContentHash.Parse(new string('a', ContentHash.Length))))],
        };

        MessageAssemblyException exception = Assert.Throws<MessageAssemblyException>(() => _fixture.Assembler.Assemble(message, AssemblyFixture.Token));

        Assert.Equal(MessageAssemblyFailure.AttachmentContentMissing, exception.Reason);
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => _fixture.Assembler.Assemble(Reply() with { MessageId = "<>" }, AssemblyFixture.Token));
        Assert.Throws<ArgumentException>(() => _fixture.Assembler.Assemble(Reply() with { Recipients = new DraftAddresses([], [], []) }, AssemblyFixture.Token));
        Assert.Throws<ArgumentException>(() => _fixture.Assembler.Assemble(Reply() with { Purpose = MessageAssemblyPurpose.DraftCopy }, AssemblyFixture.Token));
    }

    [Fact]
    public void Draft_copy_without_recipients_is_allowed()
    {
        AssembledMessage assembled = _fixture.Assembler.Assemble(
            Reply() with { Purpose = MessageAssemblyPurpose.DraftCopy, DraftRevision = 1, Recipients = new DraftAddresses([], [], []) },
            AssemblyFixture.Token);

        using MimeMessage parsed = Parse(assembled.Bytes);
        Assert.Empty(parsed.To);
    }

    [Fact]
    public void Same_input_and_random_source_give_the_same_bytes()
    {
        using var first = new AssemblyFixture();
        using var second = new AssemblyFixture();

        Assert.Equal(first.Assemble(Reply()), second.Assemble(Reply()));
    }

    [Fact]
    public async Task Assembling_to_the_store_writes_the_exact_bytes_and_returns_their_hash_and_size()
    {
        using var expected = new AssemblyFixture();
        byte[] bytes = expected.Assemble(Reply());

        StoredAssembledMessage stored = await _fixture.Assembler.AssembleToStoreAsync(Reply(), AssemblyFixture.Token);

        Assert.Equal(bytes.Length, stored.Size);
        Assert.Equal("<abcdefghijklmnopqrstuvwxyz@example.com>", stored.MessageId);
        Assert.NotNull(stored.Envelope);
        Assert.True(_fixture.Content.TryOpenRead(stored.Content, out Stream? stream));
        using (stream)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, AssemblyFixture.Token);
            Assert.Equal(bytes, copy.ToArray());
        }
    }

    [Fact]
    public void Registration_provides_one_assembler_over_the_content_store()
    {
        using ServiceProvider provider = new ServiceCollection().AddSingleton(_fixture.Content).AddMessageAssembly().BuildServiceProvider();

        IMessageAssembler assembler = provider.GetRequiredService<IMessageAssembler>();

        Assert.Same(assembler, provider.GetRequiredService<IMessageAssembler>());
        Assert.NotEmpty(assembler.Assemble(Reply(), AssemblyFixture.Token).Bytes);
    }

    private static byte[] Bytes(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
