using System.Reflection;
using System.Text;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// SMTP 寄送時 MailKit 對郵件內容做了什麼：凍結的位元組能否原樣送出並原樣存進寄件備份、8 位元內容與 8BITMIME、超長行、換行、
/// Message-ID 與 Date，以及只能傳入 MimeMessage 這件事。
/// </summary>
public sealed class SmtpContentTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Canonical_frozen_bytes_are_identical_on_the_smtp_wire_and_in_the_sent_folder()
    {
        // 規範形式：CRLF、以換行結尾、只用 7 位元傳輸編碼、明確的 Date 與寄件者網域的 Message-ID、沒有 Bcc 標頭
        MimeMessage draft = new TestMessageBuilder(115)
            .InTraditionalChinese()
            .WithFrom("王小明", "xiaoming.wang@example.com")
            .WithTo("李小華", "xiaohua.li@example.org")
            .WithHtmlBody("<p>請參考附件。</p>")
            .WithAttachment("季度報告.pdf", 4000)
            .Build()
            .Message;
        draft.MessageId = MimeUtils.GenerateMessageId("example.com");
        byte[] frozenBytes = MimeBytes.Of(draft);
        MailboxAddress envelopeSender = MailboxAddress.Parse("xiaoming.wang@example.com");
        MailboxAddress[] envelopeRecipients = [MailboxAddress.Parse("xiaohua.li@example.org"), MailboxAddress.Parse("hidden@example.net")];
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        using SmtpClient client = await ConnectAsync(smtp.Host, smtp.Port);
        ImapTestAccount account = fixture.CreateAccount();
        using ImapClient imap = await account.ConnectAsync(_cancellationToken);
        IMailFolder sentFolder = await imap.GetFolderAsync("Sent", _cancellationToken);

        MimeMessage forSmtp = MimeMessage.Load(new MemoryStream(frozenBytes), _cancellationToken);
        await client.SendAsync(forSmtp, envelopeSender, envelopeRecipients, _cancellationToken);

        MimeMessage forSent = MimeMessage.Load(new MemoryStream(frozenBytes), _cancellationToken);
        UniqueId? uid = await sentFolder.AppendAsync(new AppendRequest(forSent, MessageFlags.Seen), _cancellationToken);
        await sentFolder.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using Stream stored = await sentFolder.GetStreamAsync(uid!.Value, _cancellationToken);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, _cancellationToken);

        ReceivedSmtpMessage received = Assert.Single(smtp.Messages);
        Assert.Equal(frozenBytes, received.Data.ToArray());
        Assert.Equal(["xiaohua.li@example.org", "hidden@example.net"], received.EnvelopeRecipients);
        Assert.Equal(frozenBytes, copy.ToArray());
    }

    [Fact]
    public async Task Seven_bit_frozen_bytes_reach_the_server_unchanged_and_dot_stuffing_exists_only_on_the_wire()
    {
        MimeMessage built = new TestMessageBuilder(110)
            .WithFrom("Alice Example", "alice@example.com")
            .WithTo("Bob Example", "bob@example.org")
            .WithTextBody("First line\r\n.A line that starts with a dot\r\nLast line\r\n")
            .WithAttachment("report.bin", 2000)
            .Build()
            .Message;
        byte[] frozen = MimeBytes.Of(built);
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);

        await client.SendAsync(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken), _cancellationToken);

        Assert.Equal(frozen, Assert.Single(server.Messages).Data.ToArray());
        TranscriptEntry wire = Assert.Single(proxy.Transcript.Entries, e => e.Kind == TranscriptEntryKind.Literal);
        Assert.Equal($"<literal {frozen.Length + 1} bytes>", wire.Text);
    }

    [Fact]
    public async Task Eight_bit_content_is_kept_and_declared_with_body_8bitmime_when_the_server_supports_it()
    {
        byte[] frozen = MimeBytes.Of(EightBitMessage("第一行\r\n第二行\r\n"));
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = true });
        await using FaultProxy proxy = FaultProxy.Start(server.Host, server.Port, ProxyProtocol.Smtp);
        using SmtpClient client = await ConnectAsync(proxy.Host, proxy.Port);

        await client.SendAsync(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken), _cancellationToken);

        Assert.Equal(frozen, Assert.Single(server.Messages).Data.ToArray());
        Assert.Contains(proxy.Transcript.ClientCommands(), c => c.StartsWith("MAIL FROM:", StringComparison.Ordinal) && c.EndsWith(" BODY=8BITMIME", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Eight_bit_content_is_reencoded_in_place_when_the_server_lacks_8bitmime()
    {
        byte[] frozen = MimeBytes.Of(EightBitMessage("第一行\r\n第二行\r\n"));
        MimeMessage message = MimeMessage.Load(new MemoryStream(frozen), _cancellationToken);
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);

        await client.SendAsync(message, _cancellationToken);

        // 送出的內容與凍結的位元組不同，而且傳入的 MimeMessage 物件本身也被改寫；寄件副本不能再用這個物件序列化
        byte[] data = Assert.Single(server.Messages).Data.ToArray();
        Assert.NotEqual(frozen, data);
        Assert.Contains("Content-Transfer-Encoding: base64", Encoding.ASCII.GetString(data), StringComparison.Ordinal);
        Assert.Equal(ContentEncoding.Base64, Assert.IsType<TextPart>(message.Body).ContentTransferEncoding);
        Assert.Equal(data, MimeBytes.Of(message));
    }

    [Fact]
    public async Task Lines_longer_than_998_bytes_are_reencoded_even_when_the_server_supports_8bitmime()
    {
        MimeMessage built = EightBitMessage("A short line\r\n" + new string('x', 1200) + "\r\n");
        Assert.IsType<TextPart>(built.Body).ContentTransferEncoding = ContentEncoding.SevenBit;
        byte[] frozen = MimeBytes.Of(built);
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = true });
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);

        await client.SendAsync(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken), _cancellationToken);

        string data = Encoding.ASCII.GetString(Assert.Single(server.Messages).Data.Span);
        Assert.Contains("Content-Transfer-Encoding: quoted-printable", data, StringComparison.Ordinal);
        Assert.All(data.Split("\r\n"), line => Assert.True(line.Length <= 998));
    }

    [Fact]
    public async Task Mailkit_adds_no_message_id_or_date_and_converts_bare_line_feeds_to_crlf()
    {
        byte[] frozen = Encoding.ASCII.GetBytes("From: alice@example.com\nTo: bob@example.org\nSubject: No id, no date\n\nBody line\n");
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server.Host, server.Port);

        await client.SendAsync(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken), _cancellationToken);

        Assert.Equal(
            Encoding.ASCII.GetBytes("From: alice@example.com\r\nTo: bob@example.org\r\nSubject: No id, no date\r\n\r\nBody line\r\n"),
            Assert.Single(server.Messages).Data.ToArray());
    }

    [Fact]
    public void Messages_can_only_be_sent_as_mime_message_objects_not_as_a_stream_of_frozen_bytes()
    {
        Assert.Equal(typeof(MimeMessage), typeof(ISendRequest).GetProperty(nameof(ISendRequest.Message))?.PropertyType);
        MethodInfo[] sendMethods =
        [
            .. typeof(SmtpClient).GetMethods().Where(m => m.Name is "Send" or "SendAsync"),
            .. typeof(IMailTransportExtensions).GetMethods().Where(m => m.Name is "Send" or "SendAsync"),
        ];
        Assert.NotEmpty(sendMethods);
        Assert.DoesNotContain(sendMethods, m => m.GetParameters().Any(p => typeof(Stream).IsAssignableFrom(p.ParameterType)));
    }

    private static MimeMessage EightBitMessage(string text)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("王小明", "xiaoming.wang@example.com"));
        message.To.Add(new MailboxAddress("李小華", "xiaohua.li@example.org"));
        message.Subject = "八位元內容";
        message.Date = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(8));
        message.MessageId = "eight-bit@example.com";
        var body = new TextPart("plain");
        body.SetText(Encoding.UTF8, text);
        body.ContentTransferEncoding = ContentEncoding.EightBit;
        message.Body = body;
        return message;
    }

    private async Task<SmtpClient> ConnectAsync(string host, int port)
    {
        var client = new SmtpClient();
        await client.ConnectAsync(host, port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        return client;
    }
}
