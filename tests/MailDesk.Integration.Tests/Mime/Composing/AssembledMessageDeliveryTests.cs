using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Mime.Composing;

/// <summary>
/// 組裝的快照經 SMTP 寄出、附加到寄件備份，以及草稿副本附加到草稿資料夾之後，伺服器收到與保存的位元組都等於組裝的位元組。
/// 寄送與附加各自從位元組重新解析，SMTP 伺服器不支援 8BITMIME（MailKit 最可能改寫內容的情況）。
/// </summary>
public sealed class AssembledMessageDeliveryTests(DovecotFixture fixture) : IDisposable
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Snapshot_bytes_are_identical_on_the_smtp_wire_and_in_the_sent_folder(bool forwardAsAttachment)
    {
        AssembledMessage snapshot = Assembler().Assemble(Message(MessageAssemblyPurpose.Submission, forwardAsAttachment), _cancellationToken);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        using var client = new SmtpClient();
        await client.ConnectAsync(smtp.Host, smtp.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);

        MimeMessage forSmtp = MimeMessage.Load(new MemoryStream(snapshot.Bytes), _cancellationToken);
        await client.SendAsync(
            forSmtp,
            MailboxAddress.Parse(snapshot.Envelope!.From),
            snapshot.Envelope.Recipients.Select(MailboxAddress.Parse),
            _cancellationToken);
        byte[] stored = await AppendAndReadAsync("Sent", snapshot.Bytes);

        ReceivedSmtpMessage received = Assert.Single(smtp.Messages);
        Assert.Equal(snapshot.Bytes, received.Data.ToArray());
        Assert.Equal(["xiaohua.li@example.org", "carol@example.net", "hidden@example.net"], received.EnvelopeRecipients);
        Assert.DoesNotContain("hidden@example.net", Encoding.ASCII.GetString(received.Data.ToArray()), StringComparison.Ordinal);
        Assert.Equal(snapshot.Bytes, stored);
    }

    [Fact]
    public async Task Draft_copy_bytes_are_stored_unchanged_in_the_drafts_folder()
    {
        AssembledMessage copy = Assembler().Assemble(Message(MessageAssemblyPurpose.DraftCopy, forwardAsAttachment: true), _cancellationToken);

        byte[] stored = await AppendAndReadAsync("Drafts", copy.Bytes);

        Assert.Equal(copy.Bytes, stored);
    }

    private MessageAssembler Assembler() =>
        new(new ContentStore(Path.Combine(_scratch, "content"), NullLogger<ContentStore>.Instance));

    private async Task<byte[]> AppendAndReadAsync(string folderName, byte[] bytes)
    {
        ImapTestAccount account = fixture.CreateAccount();
        using ImapClient imap = await account.ConnectAsync(_cancellationToken);
        IMailFolder folder = await imap.GetFolderAsync(folderName, _cancellationToken);
        MimeMessage forAppend = MimeMessage.Load(new MemoryStream(bytes), _cancellationToken);
        UniqueId? uid = await folder.AppendAsync(new AppendRequest(forAppend, MessageFlags.Seen), _cancellationToken);
        await folder.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using Stream stored = await folder.GetStreamAsync(uid!.Value, _cancellationToken);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, _cancellationToken);
        return copy.ToArray();
    }

    private static MessageAssembly Message(MessageAssemblyPurpose purpose, bool forwardAsAttachment)
    {
        byte[] original = Encoding.UTF8.GetBytes(
            "From: Alice Chen <alice@example.net>\r\nSubject: =?utf-8?b?6KGM5LqL5puG?=\r\nMessage-ID: <original@example.net>\r\n"
            + "MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\n"
            + "下週的行事曆如下。\r\n" + new string('x', 1200) + "\r\n");
        byte[] image = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];
        return new MessageAssembly
        {
            Purpose = purpose,
            DraftRevision = purpose == MessageAssemblyPurpose.DraftCopy ? 3 : 0,
            From = new MessageSender("王小明", "xiaoming.wang@example.com", "replies@example.com"),
            Recipients = new DraftAddresses(
                [new EmailAddress("李小華", "xiaohua.li@example.org")],
                [new EmailAddress("Carol Example", "carol@example.net")],
                [new EmailAddress("密件收件者", "hidden@example.net")]),
            Subject = "Re: 關於第三季度營運報告的財務分析與各部門預算明細的最終確認事項",
            MessageId = "<abcdefghijklmnopqrstuvwxyz@example.com>",
            InReplyTo = "<source@example.org>",
            References = ["<root@example.org>", "<source@example.org>"],
            Date = new DateTimeOffset(2026, 12, 5, 9, 30, 0, TimeSpan.FromHours(8)),
            Format = DraftFormat.Html,
            Html = "<div dir=\"auto\"><div>" + new string('長', 400) + "</div>\n.\n<img src=\"cid:chart@example.com\"></div>",
            Text = new string('長', 400) + "\n.\nFrom here",
            Attachments =
            [
                new AssemblyAttachment("第三季度營運報告與財務分析附錄（含各部門預算明細）.pdf", "application/pdf", AttachmentContent.FromBytes(new byte[5000])),
                new AssemblyAttachment("chart.png", "image/png", AttachmentContent.FromBytes(image)) { ContentId = "chart@example.com" },
                .. forwardAsAttachment ? [new AssemblyAttachment("行事曆.eml", "message/rfc822", AttachmentContent.FromBytes(original))] : Array.Empty<AssemblyAttachment>(),
            ],
        };
    }
}
