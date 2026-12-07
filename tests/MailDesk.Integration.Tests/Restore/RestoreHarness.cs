using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Rules;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Downloads;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Restore;

/// <summary>
/// 還原後的暫停的整合測試環境：<see cref="SyncHarness"/> 的 Dovecot 帳號、故障注入代理與郵件資料庫（以手動時鐘計時，
/// 記錄新到達郵件的規則參與者登錄在寫入者上），加上產品的草稿同步、寄送的狀態機與 SMTP 傳輸（寄到行程內的 SMTP 伺服器）、
/// 寄件副本、郵件操作與規則。帳號的連線設定：收信經由代理連到 Dovecot，寄信連到行程內的 SMTP 伺服器。
/// </summary>
/// <remarks>
/// 「原來的設定檔」以 <see cref="SyncHarness"/> 自己的執行者同步、建立郵件操作、草稿與寄送；之後以還原管線的方式在另一條連線上
/// 準備資料庫（<see cref="Apply"/>），再以 <see cref="StartRestoredAsync"/> 啟動「還原的設定檔」的監督者、寄送工作者與規則
/// （它們與產品一樣從資料庫讀出暫停）。<see cref="StopRestoredAsync"/> 之後再啟動等於重新啟動應用程式。
/// </remarks>
internal sealed class RestoreHarness : IAsyncDisposable
{
    private readonly DraftChangeFeed _draftFeed = new(NullLogger<DraftChangeFeed>.Instance);
    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private int _drafts;

    private RestoreHarness(SyncHarness sync, ManualClock clock, RuleArrivalRecorder recorder)
    {
        Sync = sync;
        Clock = clock;
        RuleRecorder = recorder;
        Smtp = ScriptedSmtpServer.Start(new SmtpServerOptions());
        Connections = new StorageConnectionFactory(Path.Combine(sync.Root, "mail.db"));
        Drafts = new DraftStore(sync.Store, clock);
        Notifier = new SubmissionChangeNotifier(sync.Writer, sync.Writer);
        Submissions = new SubmissionStore(Drafts, Notifier, clock, NullLogger<SubmissionStore>.Instance);
        Service = new SubmissionService(sync.Writer, sync.Reader, Submissions, clock);
        Outbox = new StorageSubmissionReader(sync.Reader, Notifier, clock);
        MailOperations = new MailOperations(sync.Writer, sync.Operations, new MailActionPlanner());
        Rules = new RuleStore(sync.Writer, sync.Reader, clock);
        var copyStore = new SentCopyStore(Notifier, clock, NullLogger<SentCopyStore>.Instance);
        var postSend = new PostSendProcessor(sync.Reader, sync.Writer, Submissions, MailOperations, NullLogger<PostSendProcessor>.Instance);
        SentCopySource = new SentCopyWorkSource(sync.Reader, sync.Writer, copyStore, Service, postSend, Notifier, sync.Content, clock, NullLoggerFactory.Instance);
        var bodies = new StorageBodySource(sync.Reader, sync.Writer, sync.Store, sync.Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance);
        var downloads = new MessageContentDownloader(
            new ActorDownloadGateway(() => null),
            sync.Reader,
            sync.Writer,
            sync.Store,
            sync.Content,
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
            NullLogger<MessageContentDownloader>.Instance);
        DraftSource = new DraftSyncWorkSource(
            sync.Reader,
            sync.Writer,
            Drafts,
            _draftFeed,
            new MessageAssembler(sync.Content),
            bodies,
            () => downloads,
            sync.Content,
            clock,
            NullLoggerFactory.Instance,
            System.Security.Cryptography.RandomNumberGenerator.Fill,
            Notifier);
        Transport = new SmtpSubmissionTransport(
            new SmtpConnector(new TestCredentialSource("fictional-password"), new MailConnectionOptions(), NullLoggerFactory.Instance),
            sync.Content,
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
    }

    public SyncHarness Sync { get; }

    public ManualClock Clock { get; }

    public ScriptedSmtpServer Smtp { get; }

    public StorageConnectionFactory Connections { get; }

    public RuleArrivalRecorder RuleRecorder { get; }

    public RuleStore Rules { get; }

    public DraftStore Drafts { get; }

    public DraftSyncWorkSource DraftSource { get; }

    public SubmissionChangeNotifier Notifier { get; }

    public SubmissionStore Submissions { get; }

    public SubmissionService Service { get; }

    public StorageSubmissionReader Outbox { get; }

    public MailOperations MailOperations { get; }

    public SentCopyWorkSource SentCopySource { get; }

    public SmtpSubmissionTransport Transport { get; }

    public ImapTestAccount Account => Sync.Account;

    public AccountId AccountId => Sync.AccountId;

    /// <summary>還原的設定檔讀出的暫停；<see cref="StartRestoredAsync"/> 之前為 <see langword="null"/>。</summary>
    public StoredRestoreHold? Hold { get; private set; }

    /// <summary>還原核對；<see cref="StartRestoredAsync"/> 之前為 <see langword="null"/>。</summary>
    public RestoreReviewService? Review { get; private set; }

    public MailSyncSupervisor? Supervisor { get; private set; }

    public SendingWorker? Worker { get; private set; }

    public RuleEngine? Engine { get; private set; }

    /// <summary>直接啟動（不經過監督者）的執行者發布的最近一個狀態。</summary>
    public AccountSyncStatus? ActorStatus
    {
        get
        {
            lock (_gate)
            {
                return _statuses.Count > 0 ? _statuses[^1] : null;
            }
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<RestoreHarness> CreateAsync(DovecotFixture fixture)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var recorder = new RuleArrivalRecorder(clock);
        var harness = new RestoreHarness(await SyncHarness.CreateAsync(fixture, time: clock, participants: [recorder]), clock, recorder);

        // 收信經由代理連到 Dovecot，寄信連到行程內的 SMTP 伺服器；寄送凍結的是這份設定的版本，所以要在建立寄送之前寫入
        AccountConnectionSettings imap = ProtocolTestSupport.PasswordSettings(harness.Sync.Proxy.Host, harness.Sync.Proxy.Port, harness.Account.UserName);
        AccountConnectionSettings smtp = ProtocolTestSupport.SmtpPasswordSettings(harness.Smtp.Host, harness.Smtp.Port, harness.Account.UserName);
        var settings = new AccountSettingsStore(harness.Sync.Writer, harness.Sync.Reader, NullLogger<AccountSettingsStore>.Instance);
        Assert.True(await settings.WriteAsync(harness.AccountId, new AccountConnectionSettings(imap.Incoming, smtp.Outgoing), Token));
        return harness;
    }

    /// <summary>
    /// 開啟還原管線產生的設定檔資料夾（還原的設定檔），使用同一個 Dovecot 帳號。資料庫中的連線設定原樣使用：
    /// 收信與寄信都連到原來的設定檔記錄的代理與 SMTP 伺服器，所以伺服器上的變化與寄出的郵件都記錄在原來的環境中。
    /// 釋放時刪除整個資料夾。
    /// </summary>
    public static async Task<RestoreHarness> OpenRestoredAsync(DovecotFixture fixture, string root, ImapTestAccount account)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var recorder = new RuleArrivalRecorder(clock);
        return new RestoreHarness(await SyncHarness.OpenAsync(fixture, root, account, clock, [recorder]), clock, recorder);
    }

    /// <summary>以還原管線的方式在另一條連線上準備資料庫（暫停、寄送改為需要處理、排程取消）。</summary>
    public void Apply(RestoreOrigin origin)
    {
        using SqliteConnection connection = Connections.OpenWriteConnection();
        RestoredDatabasePreparation.Apply(connection, origin, Clock.GetUtcNow());
    }

    /// <summary>
    /// 啟動還原的設定檔（或重新啟動它）：從資料庫讀出暫停，啟動帶著草稿同步與寄件副本的監督者、寄送工作者與規則，
    /// 每個都檢查同一個暫停。
    /// </summary>
    public async Task StartRestoredAsync()
    {
        Assert.Null(Supervisor);
        Hold = StoredRestoreHold.Load(Connections, Sync.Writer, Clock, NullLogger<StoredRestoreHold>.Instance);
        Review = new RestoreReviewService(Sync.Reader, Hold, Outbox, Clock, NullLogger<RestoreReviewService>.Instance);
        MailSyncDependencies dependencies = RestoredDependencies(Hold);
        Supervisor = new MailSyncSupervisor(
            Sync.Reader,
            (account, publish) => new AccountSyncActor(account, dependencies, publish),
            Sync.Network,
            Clock,
            NullLogger<MailSyncSupervisor>.Instance,
            Hold);
        Worker = new SendingWorker(
            Service,
            Notifier,
            Transport,
            Sync.Dependencies.Settings,
            Sync.Reader,
            Sync.Network,
            Supervisor,
            Supervisor.OutgoingAuthenticationFailed,
            Clock,
            NullLogger<SendingWorker>.Instance,
            Hold);
        Engine = new RuleEngine(
            Sync.Writer,
            Sync.Reader,
            Sync.Writer,
            Rules,
            MailOperations,
            RuleRecorder,
            Sync.Content,
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
            Clock,
            NullLogger<RuleEngine>.Instance,
            restoreHold: Hold);
        await Supervisor.StartAsync(Token);
        await Worker.StartAsync(Token);
        await Engine.StartAsync(Token);
    }

    /// <summary>停止還原的設定檔的服務（結束應用程式）。</summary>
    public async Task StopRestoredAsync()
    {
        if (Engine is not null)
        {
            await Engine.StopAsync(Token);
            Engine.Dispose();
            Engine = null;
        }

        if (Worker is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Worker.StopAsync(timeout.Token);
            await Worker.DisposeAsync();
            Worker = null;
        }

        if (Supervisor is not null)
        {
            Clock.Advance(TimeSpan.FromSeconds(3));
            await Supervisor.StopAsync(Token);
            Supervisor = null;
        }

        Review?.Dispose();
        Review = null;
        Hold?.Dispose();
        Hold = null;
    }

    /// <summary>還原的設定檔的同步執行者使用的元件：草稿同步與寄件副本兩個寄出類工作，以及暫停。</summary>
    public MailSyncDependencies RestoredDependencies(IRestoreHold hold) =>
        Sync.Dependencies with { Outbound = [DraftSource, SentCopySource], RestoreHold = hold };

    /// <summary>不經過監督者直接啟動一個執行者（例如檢查執行者本身的閘門）。</summary>
    public (AccountSyncActor Actor, Task Run, CancellationTokenSource Stop) StartActorDirectly(IRestoreHold hold)
    {
        var stop = new CancellationTokenSource();
        var actor = new AccountSyncActor(AccountId, RestoredDependencies(hold), status =>
        {
            lock (_gate)
            {
                _statuses.Add(status);
            }
        });
        Task run = Task.Run(() => actor.RunAsync(stop.Token), CancellationToken.None);
        return (actor, run, stop);
    }

    /// <summary>監督者發布的帳號狀態。</summary>
    public AccountSyncStatus? SupervisedStatus => Supervisor?.StatusOf(AccountId);

    /// <summary>等待一個條件成立；每次檢查之間推進手動時鐘 <paramref name="advance"/>（預設不推進）。</summary>
    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description, TimeSpan? advance = null)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; supervised status: {SupervisedStatus}, actor status: {ActorStatus}");
            if (advance is { } step)
            {
                Clock.Advance(step);
            }

            await Task.Delay(50, Token);
        }
    }

    /// <summary>
    /// 等兩輪同步的時間：手動時鐘推進兩個完整一輪的間隔（分成小步，讓到期的計時器依序觸發），之間也給背景的工作一點真實時間。
    /// 暫停中沒有任何東西會在這段時間開始。
    /// </summary>
    public async Task PassTwoSyncRoundsAsync()
    {
        for (int step = 0; step < 10; step++)
        {
            Clock.Advance(SyncRoundSchedule.FullRoundInterval / 4);
            await Task.Delay(100, Token);
        }
    }

    /// <summary>建立一份已修改、沒有開著的新信（像撰寫檢視保存之後關閉），等草稿同步上傳。</summary>
    public async Task<DraftId> CreateDraftAsync(string subject)
    {
        IdentityId identity = await IdentityAsync();
        string header = $"<restored-draft-{Interlocked.Increment(ref _drafts)}-{Guid.NewGuid():N}@example.com>";
        DraftAddresses addresses = new([new EmailAddress("Bob", "bob@example.org")], [], []);
        DraftId draft = await WriteDraftAsync(t => Drafts.Create(t, new NewDraft(AccountId, DraftKind.New, header, DraftFormat.Html)
        {
            Identity = identity,
            Addresses = addresses,
            Subject = subject,
            Document = "{}",
        }));
        await WriteDraftAsync(t => Drafts.Save(t, draft, 1, new DraftContent(identity, addresses, subject, DraftFormat.Html, "{}", "<p>Draft body</p>", "Draft body"), userModified: true));
        return draft;
    }

    /// <summary>
    /// 凍結一封寄給 Bob 的郵件成寄送：草稿（編輯中改為已提交）、以產品的組裝寫入快照；<paramref name="sendAt"/> 有值時是延後寄送。
    /// 傳回寄送與快照的 Message-ID（不含角括號）。
    /// </summary>
    public async Task<(SubmissionId Submission, string MessageId)> FreezeAsync(string subject, DateTimeOffset? sendAt = null)
    {
        IdentityId identity = await IdentityAsync();
        string messageId = $"restored-{Guid.NewGuid():N}@example.com";
        DraftAddresses addresses = new([new EmailAddress("Bob", "bob@example.org")], [], []);
        DraftId draft = await WriteDraftAsync(t => Drafts.Create(t, new NewDraft(AccountId, DraftKind.New, $"<{messageId}>", DraftFormat.Html)
        {
            Identity = identity,
            Addresses = addresses,
            Subject = subject,
            Document = "{}",
        }));
        StoredAssembledMessage stored = await new MessageAssembler(Sync.Content).AssembleToStoreAsync(
            new MessageAssembly
            {
                Purpose = MessageAssemblyPurpose.Submission,
                From = new MessageSender("Me", Account.UserName),
                Recipients = addresses,
                Subject = subject,
                MessageId = messageId,
                Date = Clock.GetUtcNow(),
                Format = DraftFormat.Html,
                Html = "<p>Body</p>",
                Text = "Body",
            },
            Token);
        SubmissionId submission = await WriteDraftAsync(t => Submissions.Create(t, new NewSubmission
        {
            Draft = draft,
            Account = AccountId,
            Identity = identity,
            Content = stored.Content,
            Size = stored.Size,
            Envelope = stored.Envelope!,
            MessageId = stored.MessageId,
            Subject = subject,
            Recipients = [new EmailAddress("Bob", "bob@example.org")],
            SendAt = sendAt,
        }));
        return (submission, messageId);
    }

    /// <summary>寄送的 (提交狀態, 需要處理的原因)。</summary>
    public async Task<(string State, string? Reason)> SubmissionStateAsync(SubmissionId submission) =>
        (await Sync.QueryAsync<(string, string?)>("SELECT state, attention_reason FROM submission WHERE id = @Id", new { Id = submission.Value })).Single();

    /// <summary>直接連到伺服器（不經過代理）取得資料夾中每封郵件的 (Message-ID, 旗標)，依 Message-ID 排序。</summary>
    public async Task<IReadOnlyList<(string? MessageId, MessageFlags Flags)>> ServerFolderAsync(string path)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(Account, Token);
        FolderState state = await seeder.GetFolderStateAsync(path, Token);
        return [.. state.Messages.Select(message => (message.MessageId, message.Flags)).OrderBy(message => message.MessageId, StringComparer.Ordinal)];
    }

    /// <summary>代理記錄的所有命令（不含 IMAP 的 tag）。</summary>
    public IReadOnlyList<string> Commands() => Sync.Commands();

    public async ValueTask DisposeAsync()
    {
        await StopRestoredAsync();
        DraftSource.Dispose();
        SentCopySource.Dispose();
        Notifier.Dispose();
        await Smtp.DisposeAsync();
        await Sync.DisposeAsync();
    }

    private async Task<IdentityId> IdentityAsync() =>
        new((await Sync.QueryAsync<long>("SELECT id FROM identity WHERE account_id = @Account AND is_account = 1", new { Account = AccountId.Value })).Single());

    /// <summary>在本機操作的寫入交易中寫入，提交之後發布草稿的變動（與撰寫檢視的寫入相同）。</summary>
    private async Task<T> WriteDraftAsync<T>(Func<IWriteTransaction, T> work)
    {
        (T result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await Sync.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                T value = work(t);
                return (value, DraftStore.Changes(t).Snapshot());
            },
            Token);
        _draftFeed.Publish(changes);
        return result;
    }
}

/// <summary>規則：寄件者含 example 的郵件封存。</summary>
internal static class RestoreRules
{
    public static RuleDefinition ArchiveEverything { get; } = new()
    {
        Name = "Archive everything",
        Conditions = [new RuleCondition(RuleField.From, RuleComparison.Contains, "example")],
        Actions = [new RuleAction(RuleActionKind.Archive)],
    };
}
