using System.Text;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Dav;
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
using MailDesk.Integration.Tests.Calendar;
using MailDesk.Integration.Tests.Dav;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Dav;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Integration.Tests.Invites;

/// <summary>
/// 邀請卡片與行事曆，以與桌面程式相同的註冊方法組合郵件、寄送與邀請，行事曆的儲存、同步與寫入連到 Radicale，
/// 回覆經產品的 SMTP 傳輸寄到行程內的 SMTP 伺服器：接受並加入行事曆之後伺服器上出現資源、我的 <c>PARTSTAT</c> 正確、回覆照舊寄出；
/// 已有副本時回覆暫定，伺服器上只有我的 <c>PARTSTAT</c> 改變、其他屬性保留。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class InviteCalendarRadicaleTests(RadicaleFixture fixture) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invite-calendar", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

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
    public async Task Accepting_and_adding_to_the_calendar_creates_the_event_with_my_answer_and_still_sends_the_reply()
    {
        DavTestAccount dav = Server.CreateAccount();
        Uri work = await Server.CreateCalendarAsync(dav, "work", "Work", Token);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        using IHost host = Build(dav);
        IServiceProvider services = host.Services;
        (AccountId account, MessageId message) = await ReceiveInviteAsync(services, dav.UserName, CalendarFiles.Event(dav.UserName, "kickoff@example.org", "Kickoff", "REQUEST"));
        await EnableAsync(services, account);
        IMessageInvites invites = services.GetRequiredService<IMessageInvites>();

        InviteCalendar calendar = Assert.IsType<InviteCalendar>((await invites.GetAsync(message, Token))?.Calendar);
        Assert.Null(calendar.Copy);
        CalendarInfo chosen = Assert.Single(calendar.Calendars);
        Assert.Equal(chosen.Id, calendar.DefaultCalendar);

        InviteReplyResult result = await invites.ReplyAsync(
            new InviteReplyRequest(message, InviteAnswer.Accepted, "已接受：Kickoff", "Me 已接受這個邀請。") { AddToCalendar = chosen.Id }, Token);
        Assert.Equal(InviteReplyStatus.Queued, result.Status);
        Assert.Equal(CalendarWriteOutcome.Queued, result.Calendar?.Outcome);
        Assert.True((await invites.GetCalendarAsync(message, Token))?.Copy?.HasUnsyncedChange);

        await services.GetRequiredService<CalendarSyncService>().RunOnceAsync(account, Token);

        Uri created = Assert.Single(await ListAsync(dav, work));
        string stored = (await GetAsync(dav, created)).Content!;
        Assert.Contains("PARTSTAT=ACCEPTED", Assert.Single(CalendarFiles.Lines(stored, "ATTENDEE")), StringComparison.Ordinal);
        Assert.Empty(CalendarFiles.Lines(stored, "METHOD"));
        InviteCalendar after = Assert.IsType<InviteCalendar>(await invites.GetCalendarAsync(message, Token));
        Assert.Equal(("Work", false), (after.Copy?.CalendarName, after.Copy?.HasUnsyncedChange));

        MimeMessage sent = await DeliverAsync(services, smtp, result.Submission!.Value, dav.UserName);
        Assert.Equal("已接受：Kickoff", sent.Subject);
        Assert.Equal(CalendarFiles.Organizer, Assert.Single(sent.To.Mailboxes).Address);
    }

    [Fact]
    public async Task A_tentative_reply_with_a_copy_changes_only_my_answer_on_the_server_and_still_sends_the_reply()
    {
        DavTestAccount dav = Server.CreateAccount();
        Uri work = await Server.CreateCalendarAsync(dav, "work", "Work", Token);
        var copy = new Uri(work, "standup.ics");
        string original = CalendarFiles.Event(
            dav.UserName,
            "standup@example.org",
            "Standup",
            extra: "LOCATION:Room 7\r\nATTENDEE;CN=Other;PARTSTAT=ACCEPTED:mailto:other@example.org\r\nBEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Standup\r\nTRIGGER:-PT10M\r\nEND:VALARM\r\n");
        await Server.PutAsync(dav, copy, original, "text/calendar", Token);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        using IHost host = Build(dav);
        IServiceProvider services = host.Services;
        (AccountId account, MessageId message) = await ReceiveInviteAsync(services, dav.UserName, CalendarFiles.Event(dav.UserName, "standup@example.org", "Standup", "REQUEST"));
        await EnableAsync(services, account);
        IMessageInvites invites = services.GetRequiredService<IMessageInvites>();
        string before = (await GetAsync(dav, copy)).Content!;
        Assert.Equal("Work", (await invites.GetAsync(message, Token))?.Calendar?.Copy?.CalendarName);

        InviteReplyResult result = await invites.ReplyAsync(new InviteReplyRequest(message, InviteAnswer.Tentative, "暫定：Standup", "Me 暫定參加。"), Token);
        await services.GetRequiredService<CalendarSyncService>().RunOnceAsync(account, Token);

        Assert.Equal(CalendarWriteOutcome.Queued, result.Calendar?.Outcome);
        Uri only = Assert.Single(await ListAsync(dav, work));
        Assert.Equal(copy, only);
        string after = (await GetAsync(dav, copy)).Content!;
        Assert.Contains("PARTSTAT=TENTATIVE", Mine(after, dav.UserName), StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=NEEDS-ACTION", Mine(before, dav.UserName), StringComparison.Ordinal);

        // 除了我的與會者行，伺服器上的每一行都和之前相同（地點、其他與會者、提醒、未知的屬性、序號與時間戳記）
        Assert.Equal(Unfolded(before).Where(line => !IsMine(line, dav.UserName)), Unfolded(after).Where(line => !IsMine(line, dav.UserName)));
        Assert.Single(CalendarFiles.Lines(after, "X-MAILDESK-TEST"));
        Assert.Single(CalendarFiles.Lines(after, "BEGIN:VALARM"));

        MimeMessage sent = await DeliverAsync(services, smtp, result.Submission!.Value, dav.UserName);
        Assert.Equal("暫定：Standup", sent.Subject);
    }

    private static string Mine(string text, string me) => Unfolded(text).Single(line => IsMine(line, me));

    private static bool IsMine(string line, string me) =>
        line.StartsWith("ATTENDEE", StringComparison.Ordinal) && line.EndsWith(me, StringComparison.OrdinalIgnoreCase);

    private static string[] Unfolded(string text) => text.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Split("\r\n");

    /// <summary>
    /// 郵件、寄送與邀請以桌面程式的註冊方法；行事曆的儲存、同步、寫入與發生的查詢共用同一個郵件資料庫，帳號以 Basic 驗證連到 Radicale。
    /// </summary>
    private IHost Build(DavTestAccount dav)
    {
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
        builder.Services.AddSingleton<ISettingsStore, MemorySettings>();
        builder.Services.AddSingleton(provider => new CalendarStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            new SimpleSeriesSpans(),
            TimeProvider.System,
            NullLogger<CalendarStore>.Instance));
        builder.Services.AddSingleton<ICalendarResourceSource>(provider => provider.GetRequiredService<CalendarStore>());
        builder.Services.AddSingleton<ICalendarDirectory>(provider => new CalendarDirectory(provider.GetRequiredService<CalendarStore>(), provider.GetRequiredService<ISettingsStore>()));
        builder.Services.AddSingleton(provider => new CalendarChangeSender(provider.GetRequiredService<CalendarStore>(), NullLogger<CalendarChangeSender>.Instance));
        builder.Services.AddSingleton(provider => new CalendarSyncService(
            provider.GetRequiredService<CalendarStore>(),
            DavTestSupport.Connector(),
            new Access(Server, dav),
            provider.GetRequiredService<CalendarChangeSender>(),
            TimeProvider.System,
            NullLogger<CalendarSyncService>.Instance,
            random: () => 0.5));
        builder.Services.AddSingleton<ICalendarSync>(provider => provider.GetRequiredService<CalendarSyncService>());
        builder.Services.AddSingleton<ICalendarWrites>(provider => new CalendarWriteService(
            provider.GetRequiredService<CalendarStore>(), provider.GetRequiredService<ICalendarDirectory>(), provider.GetRequiredService<CalendarSyncService>()));
        builder.Services.AddSingleton<ICalendarOccurrenceQuery>(provider => new CalendarOccurrenceQuery(
            provider.GetRequiredService<ICalendarResourceSource>(),
            provider.GetRequiredService<ICalendarDirectory>(),
            new CalendarExpansionCache(),
            TimeProvider.System,
            NullLogger<CalendarOccurrenceQuery>.Instance));
        IHost host = builder.Build();
        host.Services.GetRequiredService<MigrationRunner>().Migrate();
        return host;
    }

    private static async Task EnableAsync(IServiceProvider services, AccountId account)
    {
        CalendarSyncService sync = services.GetRequiredService<CalendarSyncService>();
        Assert.Equal(CalendarEnableOutcome.Enabled, (await sync.EnableAsync(account, null, null, Token)).Outcome);
        Assert.Equal(CalendarSyncState.Idle, (await sync.RunOnceAsync(account, Token)).State);
    }

    /// <summary>以產品的 SMTP 傳輸送出回覆，傳回伺服器收到的郵件；信封寄給主辦人。</summary>
    private static async Task<MimeMessage> DeliverAsync(IServiceProvider services, ScriptedSmtpServer smtp, SubmissionId submission, string me)
    {
        SubmissionService submissions = services.GetRequiredService<SubmissionService>();
        SubmissionStarted started = Assert.IsType<SubmissionStarted>(await submissions.BeginAsync(submission, Token));
        var transport = new SmtpSubmissionTransport(
            new SmtpConnector(new TestCredentialSource("fictional-password"), new MailConnectionOptions(), NullLoggerFactory.Instance),
            services.GetRequiredService<ContentStore>(),
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
        SubmissionResult submitted = await transport.SubmitAsync(started.Ticket, ProtocolTestSupport.SmtpPasswordSettings(smtp.Host, smtp.Port, me), Token);
        Assert.IsType<SubmissionAccepted>(submitted);
        await submissions.RecordResultAsync(submission, submitted);
        ReceivedSmtpMessage received = Assert.Single(smtp.Messages);
        Assert.Equal([CalendarFiles.Organizer], received.EnvelopeRecipients);
        return MimeMessage.Load(new MemoryStream(received.Data.ToArray()), Token);
    }

    private async Task<IReadOnlyList<Uri>> ListAsync(DavTestAccount dav, Uri calendar)
    {
        using DavClient client = DavTestSupport.Connector().Open(DavServiceKind.CalDav, Server.BaseUri, DavTestSupport.Basic(dav), Server.Trusted());
        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(calendar, null, null, SyncCollectionSupported: false), new Dictionary<Uri, string>(), Token);
        return [.. changes.Changed.Select(member => member.Href)];
    }

    private async Task<DavResourceResult> GetAsync(DavTestAccount dav, Uri resource)
    {
        using DavClient client = DavTestSupport.Connector().Open(DavServiceKind.CalDav, Server.BaseUri, DavTestSupport.Basic(dav), Server.Trusted());
        return await client.GetAsync(resource, Token);
    }

    /// <summary>帳號（位址是 Radicale 的使用者名稱）、收件匣與一封已下載的邀請郵件（純文字內文與行事曆）。</summary>
    private static async Task<(AccountId Account, MessageId Message)> ReceiveInviteAsync(IServiceProvider services, string me, string invite)
    {
        MailStore mail = services.GetRequiredService<MailStore>();
        ContentStore content = services.GetRequiredService<ContentStore>();
        StoredContent text = await content.WriteAsync(Encoding.UTF8.GetBytes("請參加。"), Token);
        StoredContent calendar = await content.WriteAsync(Encoding.UTF8.GetBytes(invite), Token);
        return await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId account = mail.AddAccount(t, new NewAccount(me, "Me", AccountProvider.Imap));
                FolderId inbox = mail.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                mail.UpsertCollection(t, account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent);
                StoredMessage written = mail.WriteMessage(t, account, new IncomingMessage
                {
                    MessageIdHeader = "<calendar-invite@example.org>",
                    Subject = "邀請",
                    Addresses = new MessageAddresses
                    {
                        From = [new EmailAddress("Boss", CalendarFiles.Organizer)],
                        To = [new EmailAddress("Me", me)],
                    },
                    Date = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                    ReceivedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                    Parts =
                    [
                        new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                        new MessagePart("2", "text/calendar", PartRole.Other) { Charset = "utf-8" },
                    ],
                });
                mail.UpsertPlacement(t, written.Id, inbox, 1, 1, PlacementFlagSet.None);
                mail.WritePartContent(t, written.Id, "1", text.Hash.Value, text.Length);
                mail.WritePartContent(t, written.Id, "2", calendar.Hash.Value, calendar.Length);
                return (account, written.Id);
            },
            Token);
    }

    /// <summary>帳號連到 Radicale 的方式：Basic 驗證，放行測試伺服器的憑證。</summary>
    private sealed class Access(RadicaleServer server, DavTestAccount dav) : ICalendarAccountAccess
    {
        public Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarAccountConnection(
                CalendarProvider.Generic,
                dav.UserName,
                new Uri(server.BaseUri, ".well-known/caldav"),
                DavTestSupport.Basic(dav),
                server.Trusted()));

        public void RejectToken(AccountId account)
        {
        }
    }

    private sealed class MemorySettings : ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }

    /// <summary>只提供已在本機的部分：郵件內容都已下載，不連線到任何 IMAP 伺服器。</summary>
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
