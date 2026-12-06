using System.Text;
using Dapper;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using IcalCalendar = Ical.Net.Calendar;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Integration.Tests.Invites;

/// <summary>
/// 邀請的回覆以與桌面程式相同的註冊方法組合（郵件儲存、草稿、MIME 組裝、寄送、凍結與邀請），
/// 經產品的 SMTP 傳輸寄到行程內的 SMTP 伺服器：線路上的郵件寄給主辦人、是說明文字與 iTIP <c>REPLY</c> 的
/// <c>multipart/alternative</c>，行事曆只有我的與會者與答案，<c>UID</c> 與 <c>SEQUENCE</c> 沿用邀請。
/// </summary>
public sealed class InviteReplyDeliveryTests : IDisposable
{
    private const string Invite =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example Corp//Calendar//EN\r\nMETHOD:REQUEST\r\n"
        + "BEGIN:VEVENT\r\nUID:delivery-1@example.org\r\nSEQUENCE:4\r\nDTSTAMP:20261201T010000Z\r\n"
        + "DTSTART;TZID=Asia/Taipei:20261210T090000\r\nDTEND;TZID=Asia/Taipei:20261210T100000\r\nSUMMARY:季度檢討\r\n"
        + "ORGANIZER;CN=王主辦:mailto:organizer@example.org\r\n"
        + "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com\r\n"
        + "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:bob@example.net\r\n"
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invite-delivery", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    [Fact]
    public async Task An_accepted_invite_reaches_the_smtp_server_as_an_itip_reply_to_the_organizer()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IMessageContentService>(provider => new LocalContent(provider.GetRequiredService<IStorageReader>(), provider.GetRequiredService<ContentStore>()));
        builder.Services.AddIdentityDirectory();
        builder.Services.AddCompose();
        builder.Services.AddMessageAssembly();
        builder.Services.AddSending();
        builder.Services.AddSendFreezing();
        builder.Services.AddInvites();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        MessageId invite = await ReceiveInviteAsync(services);

        IMessageInvites invites = services.GetRequiredService<IMessageInvites>();
        Assert.IsType<StorageMessageInvites>(invites);
        InviteReplyResult result = await invites.ReplyAsync(new InviteReplyRequest(invite, InviteAnswer.Accepted, "已接受：季度檢討", "Me 已接受這個邀請。"), Token);
        Assert.Equal(InviteReplyStatus.Queued, result.Status);

        SubmissionService submissions = services.GetRequiredService<SubmissionService>();
        SubmissionStarted started = Assert.IsType<SubmissionStarted>(await submissions.BeginAsync(result.Submission!.Value, Token));
        var transport = new SmtpSubmissionTransport(
            new SmtpConnector(new TestCredentialSource("fictional-password"), new MailConnectionOptions(), NullLoggerFactory.Instance),
            services.GetRequiredService<ContentStore>(),
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
        SubmissionResult submitted = await transport.SubmitAsync(started.Ticket, ProtocolTestSupport.SmtpPasswordSettings(server.Host, server.Port, "me@example.com"), Token);
        Assert.IsType<SubmissionAccepted>(submitted);
        await submissions.RecordResultAsync(result.Submission.Value, submitted);

        ReceivedSmtpMessage received = Assert.Single(server.Messages);
        Assert.Equal("me@example.com", received.EnvelopeFrom);
        Assert.Equal(["organizer@example.org"], received.EnvelopeRecipients);
        using MimeMessage message = MimeMessage.Load(new MemoryStream(received.Data.ToArray()), Token);
        Assert.Equal("已接受：季度檢討", message.Subject);
        Assert.Equal("organizer@example.org", Assert.Single(message.To.Mailboxes).Address);
        MultipartAlternative alternative = Assert.IsType<MultipartAlternative>(message.Body);
        Assert.Equal(["text/plain", "text/calendar"], alternative.Select(part => part.ContentType.MimeType));
        TextPart calendarPart = Assert.IsType<TextPart>(alternative[1]);
        Assert.Equal("REPLY", calendarPart.ContentType.Parameters["method"]);

        IcalCalendar calendar = IcalCalendar.Load(calendarPart.Text)!;
        Assert.Equal("REPLY", calendar.Method);
        CalendarEvent item = Assert.Single(calendar.Events);
        Assert.Equal(("delivery-1@example.org", 4), (item.Uid, item.Sequence));
        Assert.Equal("mailto:organizer@example.org", item.Organizer!.Value!.OriginalString);
        Attendee attendee = Assert.Single(item.Attendees);
        Assert.Equal(("mailto:me@example.com", "ACCEPTED"), (attendee.Value!.OriginalString, attendee.ParticipationStatus));
        Assert.DoesNotContain("bob@example.net", Encoding.ASCII.GetString(received.Data.Span), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(InviteAnswer.Accepted, (await invites.GetAsync(invite, Token))?.Answer);
    }

    /// <summary>帳號、收件匣與一封邀請郵件（純文字內文與行事曆的 <c>multipart/alternative</c>），兩個部分都已下載。</summary>
    private static async Task<MessageId> ReceiveInviteAsync(IServiceProvider services)
    {
        MailStore mail = services.GetRequiredService<MailStore>();
        ContentStore content = services.GetRequiredService<ContentStore>();
        StoredContent text = await content.WriteAsync(Encoding.UTF8.GetBytes("請參加季度檢討。"), Token);
        StoredContent calendar = await content.WriteAsync(Encoding.UTF8.GetBytes(Invite), Token);
        return await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId account = mail.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                FolderId inbox = mail.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                mail.UpsertCollection(t, account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent);
                StoredMessage written = mail.WriteMessage(t, account, new IncomingMessage
                {
                    MessageIdHeader = "<delivery-invite@example.org>",
                    Subject = "邀請：季度檢討",
                    Addresses = new MessageAddresses
                    {
                        From = [new EmailAddress("王主辦", "organizer@example.org")],
                        To = [new EmailAddress("Me", "me@example.com")],
                    },
                    Date = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                    ReceivedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                    Parts =
                    [
                        new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                        new MessagePart("2", "text/calendar", PartRole.Other) { Charset = "utf-8" },
                    ],
                });
                mail.UpsertPlacement(t, written.Id, inbox, 1, 1, PlacementFlagSet.None);
                mail.WritePartContent(t, written.Id, "1", text.Hash.Value, text.Length);
                mail.WritePartContent(t, written.Id, "2", calendar.Hash.Value, calendar.Length);
                return written.Id;
            },
            Token);
    }

    /// <summary>只提供已在本機的部分：這個測試的郵件內容都已下載，不連線到任何 IMAP 伺服器。</summary>
    private sealed class LocalContent(IStorageReader reader, ContentStore content) : IMessageContentService
    {
        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MessageContentResult>>([.. request.Messages.Select(message => new MessageContentResult(message, ContentOutcome.Completed))]);

        public async Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            string? hash = await reader.ReadAsync(
                (connection, transaction) => connection.ExecuteScalar<string?>(
                    "SELECT content_hash FROM message_part WHERE message_id = @id AND section = @section",
                    new { id = message.Value, section },
                    transaction),
                cancellationToken);
            if (hash is null || !content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream))
            {
                return ContentOutcome.NeedsConnection;
            }

            await using (stream)
            {
                await stream.CopyToAsync(destination, cancellationToken);
            }

            return ContentOutcome.Completed;
        }

        public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RawExportResult(ContentOutcome.NeedsConnection, []));
    }
}
