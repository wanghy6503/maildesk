using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Invites.Calendar;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 郵件的部分以與桌面程式相同的註冊方法組合（郵件儲存、身分、草稿、MIME 組裝、寄送、凍結），行事曆的儲存、同步與編輯對 Radicale，
/// 送出意圖時以 MailDesk 的規劃者記錄邀請，寄送服務以同一個資料庫寄出。邀請郵件的卡片（帶行事曆的部分）與卡片上的行事曆動作
/// 也接在同一個資料庫，移除被取消的事件使用同一個編輯服務。帳號的位址就是 Radicale 的使用者名稱。
/// </summary>
internal sealed class CalendarInvitationEnvironment : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly RadicaleServer _server;
    private readonly HashSet<long> _delivered = [];
    private long _received;

    private CalendarInvitationEnvironment(IHost host, RadicaleServer server, DavTestAccount dav, AccountId account)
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
        Writes = new CalendarWriteService(Store, Directory, Sync);
        Invites = new StorageMessageInvites(
            reader,
            writer,
            services.GetRequiredService<IMessageContentService>(),
            services.GetRequiredService<IIdentityDirectory>(),
            services.GetRequiredService<DraftStore>(),
            services.GetRequiredService<ISendFreezer>(),
            services.GetRequiredService<ContentStore>(),
            TimeProvider.System,
            RandomNumberGenerator.Fill,
            NullLogger<StorageMessageInvites>.Instance,
            new InviteCalendarPlanner(Sync, Writes, new NoOccurrences(), new MemorySettings(), TimeProvider.System, NullLogger<InviteCalendarPlanner>.Instance));
        Actions = new InviteCalendarActionService(Invites, reader, Store, Editing, Invitations, TimeProvider.System, CultureInfo.GetCultureInfo("en"), Editing);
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

    public CalendarWriteService Writes { get; }

    public StorageMessageInvites Invites { get; }

    public InviteCalendarActionService Actions { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<CalendarInvitationEnvironment> CreateAsync(RadicaleServer server, string root)
    {
        DavTestAccount dav = server.CreateAccount();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IMessageContentService>(provider => new LocalContent(provider.GetRequiredService<IStorageReader>(), provider.GetRequiredService<ContentStore>()));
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
        return new CalendarInvitationEnvironment(host, server, dav, account);
    }

    public async Task EnableAndSyncAsync()
    {
        Assert.Equal(CalendarEnableOutcome.Enabled, (await Sync.EnableAsync(Account, null, null, Token)).Outcome);
        Assert.Equal(CalendarSyncState.Idle, (await Sync.RunOnceAsync(Account, Token)).State);
    }

    /// <summary>同步一輪：送出待送出的意圖並取回伺服器的變更。</summary>
    public async Task SyncAsync() => Assert.Equal(CalendarSyncState.Idle, (await Sync.RunOnceAsync(Account, Token)).State);

    /// <summary>以另一個連線同步行事曆的變更清單，列出伺服器上的資源名稱。</summary>
    public async Task<IReadOnlyList<Uri>> ListAsync(Uri calendar)
    {
        using DavClient client = DavTestSupport.Connector().Open(DavServiceKind.CalDav, _server.BaseUri, DavTestSupport.Basic(Dav), _server.Trusted());
        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(calendar, null, null, SyncCollectionSupported: false), new Dictionary<Uri, string>(), Token);
        return [.. changes.Changed.Select(member => member.Href)];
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

    /// <summary>寄送服務處理記錄，再把還沒有寄出的寄送經產品的 SMTP 傳輸寄到 <paramref name="smtp"/>。</summary>
    public async Task DeliverAsync(ScriptedSmtpServer smtp)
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

    /// <summary>
    /// 一封收到的郵件：純文字內文與行事曆的部分（都已下載），寄件者是 <paramref name="from"/>。
    /// 行事曆的部分以 <paramref name="charset"/> 編碼並宣告它；沒有指定時是 UTF-8。
    /// </summary>
    public async Task<MessageId> ReceiveAsync(string calendar, string from, string subject, Encoding? charset = null)
    {
        Encoding encoding = charset ?? Encoding.UTF8;
        IServiceProvider services = _host.Services;
        MailStore mail = services.GetRequiredService<MailStore>();
        ContentStore content = services.GetRequiredService<ContentStore>();
        StoredContent text = await content.WriteAsync(Encoding.UTF8.GetBytes(subject), Token);
        StoredContent part = await content.WriteAsync(encoding.GetBytes(calendar), Token);
        long uid = ++_received;
        return await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                FolderId inbox = mail.UpsertCollection(t, Account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                StoredMessage written = mail.WriteMessage(t, Account, new IncomingMessage
                {
                    MessageIdHeader = $"<received{uid}@example.org>",
                    Subject = subject,
                    Addresses = new MessageAddresses { From = [new EmailAddress(null, from)], To = [new EmailAddress("Me", Me)] },
                    Date = DateTimeOffset.UtcNow,
                    ReceivedAt = DateTimeOffset.UtcNow,
                    Parts =
                    [
                        new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                        new MessagePart("2", "text/calendar", PartRole.Other) { Charset = encoding.WebName },
                    ],
                });
                mail.UpsertPlacement(t, written.Id, inbox, 1, uid, PlacementFlagSet.None);
                mail.WritePartContent(t, written.Id, "1", text.Hash.Value, text.Length);
                mail.WritePartContent(t, written.Id, "2", part.Hash.Value, part.Length);
                return written.Id;
            },
            Token);
    }

    /// <summary>行事曆中名稱是 <paramref name="name"/> 的資源。</summary>
    public async Task<CalendarResourceId> ResourceAsync(string name) =>
        new(Assert.Single(await QueryAsync<long>("SELECT id FROM calendar_resource WHERE href LIKE @name", new { name = "%/" + name })));

    /// <summary>伺服器上一個資源的內容（以另一個連線讀取）。</summary>
    public async Task<string> ServerContentAsync(Uri resource)
    {
        using DavClient client = DavTestSupport.Connector().Open(DavServiceKind.CalDav, _server.BaseUri, DavTestSupport.Basic(Dav), _server.Trusted());
        return (await client.GetAsync(resource, Token)).Content!;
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
        Invites.Dispose();
        Writes.Dispose();
        Invitations.Dispose();
        Editing.Dispose();
        Directory.Dispose();
        await Sync.DisposeAsync();
        _host.Dispose();
    }

    private sealed class Access(CalendarInvitationEnvironment environment) : ICalendarAccountAccess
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

    private sealed class NoOccurrences : ICalendarOccurrenceQuery
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(CalendarWindow window, CalendarOccurrenceFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);

        public Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(CalendarWindow slot, CalendarConflictCriteria criteria, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);
    }
}
