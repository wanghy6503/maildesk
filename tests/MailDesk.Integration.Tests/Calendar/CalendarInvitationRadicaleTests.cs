using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Dav;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Dav;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 伺服器不代寄邀請時由 MailDesk 寄出（Radicale 沒有排程寄件匣）：事件的編輯寫入 Radicale，寫入確認時記錄的邀請由寄送服務凍結，
/// 經產品的 SMTP 傳輸寄到行程內的 SMTP 伺服器。建立有來賓的事件寄出一封 <c>REQUEST</c>、移除一位來賓時他收到 <c>CANCEL</c>、
/// 刪除事件時來賓收到 <c>CANCEL</c>；能力描述是伺服器代寄時沒有任何郵件。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarInvitationRadicaleTests(RadicaleFixture fixture) : IDisposable
{
    private const string Bob = "bob@example.net";
    private const string Carol = "carol@example.org";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invitation-delivery", Guid.NewGuid().ToString("N"));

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
    public async Task Creating_removing_a_guest_and_deleting_send_a_request_and_cancellations_over_smtp()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using Delivery environment = await Delivery.CreateAsync(fixture.Server, _root);
        await fixture.Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(Token));

        CalendarEventEditResult created = await environment.Editing.CreateAsync(
            new CalendarCreateRequest(calendar.Id, Fields("Planning", [Guest(Bob), Guest(Carol)])),
            Token);
        Assert.Equal(CalendarEditOutcome.Queued, created.Outcome);
        await environment.SyncAndSendAsync(smtp);

        MimeMessage request = Assert.Single(smtp.Messages.Select(Parse));
        Assert.Equal("Invitation: Planning", request.Subject);
        Assert.Equal([Bob, Carol], request.To.Mailboxes.Select(box => box.Address));
        Assert.Equal(environment.Me, request.From.Mailboxes.Single().Address);
        TextPart part = Calendar(request);
        Assert.Equal("REQUEST", part.ContentType.Parameters["method"]);
        Assert.Contains("METHOD:REQUEST", part.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN:VALARM", part.Text, StringComparison.Ordinal);

        EditableCalendarEvent target = (await environment.Editing.LoadAsync(created.Resource!.Value, null, Token))!;
        await environment.Editing.UpdateAsync(
            new CalendarUpdateRequest(target.Resource, null, CalendarEditScope.AllOccurrences, target.Fields, target.Fields with { Guests = [.. target.Fields.Guests.Where(guest => guest.Person.Address != Carol)] }),
            Token);
        await environment.SyncAndSendAsync(smtp);

        List<MimeMessage> afterRemoval = [.. smtp.Messages.Skip(1).Select(Parse)];
        Assert.Equal(2, afterRemoval.Count);
        MimeMessage update = Assert.Single(afterRemoval, mail => Calendar(mail).ContentType.Parameters["method"] == "REQUEST");
        Assert.Equal([Bob], update.To.Mailboxes.Select(box => box.Address));
        MimeMessage removed = Assert.Single(afterRemoval, mail => Calendar(mail).ContentType.Parameters["method"] == "CANCEL");
        Assert.Equal([Carol], removed.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("Canceled: Planning", removed.Subject);

        EditableCalendarEvent remaining = (await environment.Editing.LoadAsync(created.Resource.Value, null, Token))!;
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(remaining.Resource, null, CalendarEditScope.AllOccurrences, remaining.Fields), Token);
        await environment.SyncAndSendAsync(smtp);

        MimeMessage cancel = Parse(Assert.Single(smtp.Messages.Skip(3)));
        Assert.Equal([Bob], cancel.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("CANCEL", Calendar(cancel).ContentType.Parameters["method"]);
        Assert.Contains("STATUS:CANCELLED", Calendar(cancel).Text, StringComparison.Ordinal);
        Assert.Equal([4L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_invitation WHERE state = 'done'"));
    }

    [Fact]
    public async Task No_mail_is_sent_when_the_server_sends_the_invitations()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using Delivery environment = await Delivery.CreateAsync(fixture.Server, _root);
        await fixture.Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(Token));
        await environment.ExecuteAsync(
            "UPDATE calendar SET capabilities = @capabilities",
            new { capabilities = (CalendarCapabilities.Unknown(canWrite: true) with { ServerSendsInvitations = true }).Serialize() });

        CalendarEventEditResult created = await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, Fields("Planning", [Guest(Bob)])), Token);
        Assert.Equal(CalendarEditOutcome.Queued, created.Outcome);
        await environment.SendWithoutSyncAsync(smtp);

        Assert.Empty(smtp.Messages);
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_invitation"));
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_change"));
    }

    private static CalendarAttendee Guest(string address) => new(new InvitePerson(null, address), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction);

    private static CalendarEventFields Fields(string summary, IReadOnlyList<CalendarAttendee> guests) => new()
    {
        Summary = summary,
        Location = "Room 9",
        Start = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8))),
        End = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.FromHours(8))),
        TimeZone = "Asia/Taipei",
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
        Guests = guests,
    };

    private static MimeMessage Parse(ReceivedSmtpMessage message) => MimeMessage.Load(new MemoryStream(message.Data.ToArray()), Token);

    private static TextPart Calendar(MimeMessage message) =>
        message.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar"));

    /// <summary>
    /// 郵件的部分以與桌面程式相同的註冊方法組合（郵件儲存、身分、草稿、MIME 組裝、寄送、凍結），行事曆的儲存、同步與編輯對 Radicale，
    /// 送出意圖時以 MailDesk 的規劃者記錄邀請，寄送服務以同一個資料庫寄出。帳號的位址就是 Radicale 的使用者名稱。
    /// </summary>
    private sealed class Delivery : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly RadicaleServer _server;
        private readonly HashSet<long> _delivered = [];

        private Delivery(IHost host, RadicaleServer server, DavTestAccount dav, AccountId account)
        {
            _host = host;
            _server = server;
            Dav = dav;
            Account = account;
            IServiceProvider services = host.Services;
            IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
            IStorageReader reader = services.GetRequiredService<IStorageReader>();
            Store = new CalendarStore(writer, reader, new SimpleSeriesSpans(), TimeProvider.System, NullLogger<CalendarStore>.Instance);
            Directory = new CalendarDirectory(Store, new MemorySettings());
            var planner = new CalendarInvitationPlanner(TimeProvider.System, CultureInfo.GetCultureInfo("en"));
            Sender = new CalendarChangeSender(Store, NullLogger<CalendarChangeSender>.Instance, planner: planner);
            Sync = new CalendarSyncService(Store, DavTestSupport.Connector(), new Access(this), Sender, TimeProvider.System, NullLogger<CalendarSyncService>.Instance, services.GetService<IChangeSetFeed>(), random: () => 0.5);
            Editing = new CalendarEditingService(Store, Directory, new MemorySettings(), TimeProvider.System, NullLogger<CalendarEditingService>.Instance, Sync);
            Invitations = new CalendarInvitationSender(
                reader,
                writer,
                services.GetRequiredService<IIdentityDirectory>(),
                services.GetRequiredService<DraftStore>(),
                services.GetRequiredService<ISendFreezer>(),
                services.GetRequiredService<ContentStore>(),
                TimeProvider.System,
                RandomNumberGenerator.Fill,
                NullLogger<CalendarInvitationSender>.Instance,
                Store);
        }

        public DavTestAccount Dav { get; }

        public AccountId Account { get; }

        public string Me => Dav.UserName;

        public CalendarStore Store { get; }

        public CalendarDirectory Directory { get; }

        public CalendarChangeSender Sender { get; }

        public CalendarSyncService Sync { get; }

        public CalendarEditingService Editing { get; }

        public CalendarInvitationSender Invitations { get; }

        public static async Task<Delivery> CreateAsync(RadicaleServer server, string root)
        {
            DavTestAccount dav = server.CreateAccount();
            HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
            builder.Services.AddSingleton(ProfileLayout.Resolve(root));
            builder.Services.AddMailboxStorage();
            builder.Services.AddSingleton<IMessageContentService, NoContent>();
            builder.Services.AddIdentityDirectory();
            builder.Services.AddCompose();
            builder.Services.AddMessageAssembly();
            builder.Services.AddSending();
            builder.Services.AddSendFreezing();
            IHost host = builder.Build();
            host.Services.GetRequiredService<MigrationRunner>().Migrate();
            MailStore mail = host.Services.GetRequiredService<MailStore>();
            AccountId account = await host.Services.GetRequiredService<IStorageWriter>().ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.Sync,
                t =>
                {
                    AccountId id = mail.AddAccount(t, new NewAccount(dav.UserName, "Me", AccountProvider.Imap));
                    mail.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                    mail.UpsertCollection(t, id, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent);
                    return id;
                },
                Token);
            return new Delivery(host, server, dav, account);
        }

        public async Task EnableAndSyncAsync()
        {
            Assert.Equal(CalendarEnableOutcome.Enabled, (await Sync.EnableAsync(Account, null, null, Token)).Outcome);
            Assert.Equal(CalendarSyncState.Idle, (await Sync.RunOnceAsync(Account, Token)).State);
        }

        /// <summary>同步一輪（送出意圖、記錄邀請），寄送服務處理記錄，再把新的寄送經 SMTP 寄出。</summary>
        public async Task SyncAndSendAsync(ScriptedSmtpServer smtp)
        {
            Assert.Equal(CalendarSyncState.Idle, (await Sync.RunOnceAsync(Account, Token)).State);
            await DeliverAsync(smtp);
        }

        /// <summary>不先同步（行事曆的能力描述維持測試設定的值），直接以帳號的連線送出意圖，再寄出記錄的邀請。</summary>
        public async Task SendWithoutSyncAsync(ScriptedSmtpServer smtp)
        {
            using (DavClient client = DavTestSupport.Connector().Open(DavServiceKind.CalDav, _server.BaseUri, DavTestSupport.Basic(Dav), _server.Trusted()))
            {
                Assert.Equal(CalendarSendStop.Completed, (await Sender.SendAsync(Account, client, Token)).Stop);
            }

            await DeliverAsync(smtp);
        }

        private async Task DeliverAsync(ScriptedSmtpServer smtp)
        {
            await Invitations.ProcessAsync(Token);
            IServiceProvider services = _host.Services;
            SubmissionService submissions = services.GetRequiredService<SubmissionService>();
            var transport = new SmtpSubmissionTransport(
                new SmtpConnector(new TestCredentialSource("fictional-password"), new MailConnectionOptions(), NullLoggerFactory.Instance),
                services.GetRequiredService<ContentStore>(),
                TimeProvider.System,
                NullLogger<SmtpSubmissionTransport>.Instance);
            foreach (long id in await QueryAsync<long>("SELECT id FROM submission ORDER BY id"))
            {
                if (!_delivered.Add(id))
                {
                    continue;
                }

                var submission = new SubmissionId(id);
                SubmissionStarted started = Assert.IsType<SubmissionStarted>(await submissions.BeginAsync(submission, Token));
                SubmissionResult result = await transport.SubmitAsync(started.Ticket, ProtocolTestSupport.SmtpPasswordSettings(smtp.Host, smtp.Port, Me), Token);
                Assert.IsType<SubmissionAccepted>(result);
                await submissions.RecordResultAsync(submission, result);
            }
        }

        public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
            _host.Services.GetRequiredService<IStorageReader>().ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

        public Task<int> ExecuteAsync(string sql, object? parameters = null) =>
            _host.Services.GetRequiredService<IStorageWriter>().ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => transaction.Connection.Execute(sql, parameters, transaction.Transaction),
                Token);

        public async ValueTask DisposeAsync()
        {
            Invitations.Dispose();
            Editing.Dispose();
            Directory.Dispose();
            await Sync.DisposeAsync();
            _host.Dispose();
        }

        private sealed class Access(Delivery environment) : ICalendarAccountAccess
        {
            public Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default) =>
                Task.FromResult(new CalendarAccountConnection(
                    CalendarProvider.Generic,
                    environment.Dav.UserName,
                    new Uri(environment._server.BaseUri, ".well-known/caldav"),
                    DavTestSupport.Basic(environment.Dav),
                    environment._server.Trusted()));

            public void RejectToken(AccountId account)
            {
            }
        }

        private sealed class MemorySettings : Core.Settings.ISettingsStore
        {
            private readonly Dictionary<string, object?> _sections = [];

            public Core.Settings.SettingsRecovery? Recovery => null;

            public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

            public void Write<T>(string section, T value) => _sections[section] = value;
        }

        /// <summary>這個測試不下載任何郵件內容。</summary>
        private sealed class NoContent : IMessageContentService
        {
            public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<MessageContentResult>>([]);

            public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(ContentOutcome.NeedsConnection);

            public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(new RawExportResult(ContentOutcome.NeedsConnection, []));
        }
    }
}
