using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Sending.SentCopy;

/// <summary>伺服器資料夾中的一封郵件。</summary>
/// <param name="Uid">UID。</param>
/// <param name="MessageId">Message-ID（不含角括號）。</param>
/// <param name="Flags">系統旗標。</param>
/// <param name="Keywords">關鍵字。</param>
/// <param name="Bytes">伺服器保存的完整位元組。</param>
internal sealed record ServerCopy(uint Uid, string? MessageId, MessageFlags Flags, IReadOnlySet<string> Keywords, byte[] Bytes);

/// <summary>
/// 寄件副本的整合測試環境：<see cref="SyncHarness"/> 的 Dovecot 帳號、故障注入代理（可選的命令改寫中繼）與郵件資料庫，
/// 以手動時鐘計時；產品的寄送狀態機、SMTP 傳輸（寄到行程內的 SMTP 伺服器）、寄件副本與送出後的處理，
/// 以及帶著寄件副本工作的同步執行者（由這裡啟動與停止）。
/// </summary>
internal sealed class SentCopyHarness : IAsyncDisposable
{
    public const string Sender = "me@example.com";

    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private CancellationTokenSource? _stop;
    private Task? _run;

    private SentCopyHarness(SyncHarness sync, ManualClock clock)
    {
        Sync = sync;
        Clock = clock;
        Smtp = ScriptedSmtpServer.Start(new SmtpServerOptions());
        Notifier = new SubmissionChangeNotifier(sync.Writer, sync.Writer);
        Submissions = new SubmissionStore(new DraftRows(), Notifier, clock, NullLogger<SubmissionStore>.Instance);
        Service = new SubmissionService(sync.Writer, sync.Reader, Submissions, clock);
        CopyStore = new SentCopyStore(Notifier, clock, NullLogger<SentCopyStore>.Instance);
        Commands = new SentCopyCommands(sync.Writer, CopyStore);
        var operations = new MailOperations(sync.Writer, sync.Operations, new MailActionPlanner());
        var postSend = new PostSendProcessor(sync.Reader, sync.Writer, Submissions, operations, NullLogger<PostSendProcessor>.Instance);
        Source = new SentCopyWorkSource(sync.Reader, sync.Writer, CopyStore, Service, postSend, Notifier, sync.Content, clock, NullLoggerFactory.Instance);
        Outbox = new StorageSubmissionReader(sync.Reader, Notifier, clock);
        Transport = new SmtpSubmissionTransport(
            new SmtpConnector(new TestCredentialSource("fictional-password"), new MailConnectionOptions(), NullLoggerFactory.Instance),
            sync.Content,
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
    }

    public SyncHarness Sync { get; }

    public ManualClock Clock { get; }

    public ScriptedSmtpServer Smtp { get; }

    public SubmissionChangeNotifier Notifier { get; }

    public SubmissionStore Submissions { get; }

    public SubmissionService Service { get; }

    public SentCopyStore CopyStore { get; }

    public SentCopyCommands Commands { get; }

    public SentCopyWorkSource Source { get; }

    public StorageSubmissionReader Outbox { get; }

    public SmtpSubmissionTransport Transport { get; }

    public AccountSyncActor? Actor { get; private set; }

    public ImapTestAccount Account => Sync.Account;

    public AccountId AccountId => Sync.AccountId;

    public AccountSyncStatus? Status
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

    public static async Task<SentCopyHarness> CreateAsync(DovecotFixture fixture, bool withRewriter = false, string[]? hideCapabilities = null)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        return new(await SyncHarness.CreateAsync(fixture, time: clock, withRewriter: withRewriter, hideCapabilities: hideCapabilities), clock);
    }

    /// <summary>以新的實例啟動帶著寄件副本工作的同步執行者，等第一次完成完整的一輪。</summary>
    public async Task StartAndSyncAsync()
    {
        Assert.Null(_run);
        _stop = new CancellationTokenSource();
        Actor = new AccountSyncActor(AccountId, Sync.Dependencies with { Outbound = [Source] }, Record);
        AccountSyncActor actor = Actor;
        CancellationToken stop = _stop.Token;
        _run = Task.Run(() => actor.RunAsync(stop), CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(Status is { State: AccountSyncState.Synced, LastFullRoundCompletedAt: not null }), "the first completed sync");
    }

    public async Task StopActorAsync()
    {
        if (_run is null)
        {
            return;
        }

        await _stop!.CancelAsync();
        Clock.Advance(TimeSpan.FromSeconds(3));
        await _run.WaitAsync(SyncHarness.Timeout, Token);
        await Actor!.DisposeAsync();
        _stop.Dispose();
        _stop = null;
        _run = null;
    }

    /// <summary>要求立即同步，等它完成。</summary>
    public async Task SyncNowAsync()
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        DateTimeOffset requestedAt = Clock.GetUtcNow();
        Actor!.SyncNow();
        await WaitUntilAsync(
            () => Task.FromResult(Status is { State: AccountSyncState.Synced } status && status.LastFullRoundCompletedAt >= requestedAt),
            "a sync requested now");
    }

    /// <summary>等待一個條件成立；<paramref name="advance"/> 不是空的時候每次檢查之間推進手動時鐘。</summary>
    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description, TimeSpan? advance = null)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (!await condition())
        {
            if (_run is { IsFaulted: true } run)
            {
                throw new InvalidOperationException("The sync actor failed unexpectedly.", run.Exception);
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {Status}");
            if (advance is { } step)
            {
                Clock.Advance(step);
            }

            await Task.Delay(50, Token);
        }
    }

    /// <summary>
    /// 凍結一份草稿成寄送：以產品的組裝寫入規範形式的快照（Message-ID 以 example.com 為網域），收件者 Bob。
    /// 可以指定回覆或轉寄的來源郵件與送出動作。
    /// </summary>
    public async Task<Frozen> FreezeAsync(string subject, MessageId? source = null, SubmissionReplyKind? replyKind = null, SendAction action = SendAction.Send)
    {
        long identity = (await Sync.QueryAsync<long>("SELECT id FROM identity WHERE account_id = @Account AND is_account = 1", new { Account = AccountId.Value })).Single();
        string messageId = $"sent-{Guid.NewGuid():N}@example.com";
        DraftId draft = await Sync.WriteAsync(t => new DraftId(t.Connection.ExecuteScalar<long>(
            "INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at) VALUES (@account, @identity, 'new', @messageId, 0, 0) RETURNING id",
            new { account = AccountId.Value, identity, messageId = $"<{messageId}>" },
            t.Transaction)));
        StoredAssembledMessage stored = await new MessageAssembler(Sync.Content).AssembleToStoreAsync(
            new MessageAssembly
            {
                Purpose = MessageAssemblyPurpose.Submission,
                From = new MessageSender("Me", Sender),
                Recipients = new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], []),
                Subject = subject,
                MessageId = messageId,
                Date = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                Format = DraftFormat.Html,
                Html = "<p>內容</p>",
                Text = "內容",
            },
            Token);
        SubmissionId submission = await Sync.WriteAsync(t => Submissions.Create(t, new NewSubmission
        {
            Draft = draft,
            Account = AccountId,
            Identity = new IdentityId(identity),
            Content = stored.Content,
            Size = stored.Size,
            Envelope = stored.Envelope!,
            MessageId = stored.MessageId,
            Subject = subject,
            Recipients = [new EmailAddress("Bob", "bob@example.org")],
            SourceMessage = source,
            ReplyKind = replyKind,
            Action = action,
        }));
        Assert.True(Sync.Content.TryOpenRead(stored.Content, out Stream? stream));
        using var bytes = new MemoryStream();
        await using (stream)
        {
            await stream.CopyToAsync(bytes, Token);
        }

        return new Frozen(submission, messageId, bytes.ToArray());
    }

    /// <summary>以寄送工作者的順序提交一次到行程內的 SMTP 伺服器，並確認伺服器接受了它。</summary>
    public async Task SubmitAsync(Frozen frozen)
    {
        SubmissionStarted started = Assert.IsType<SubmissionStarted>(await Service.BeginAsync(frozen.Submission, Token));
        SubmissionResult result = await Transport.SubmitAsync(started.Ticket, ProtocolTestSupport.SmtpPasswordSettings(Smtp.Host, Smtp.Port, Sender), Token);
        Assert.IsType<SubmissionAccepted>(result);
        Assert.Equal(SubmissionCommandStatus.Completed, (await Service.RecordResultAsync(frozen.Submission, result)).Status);
    }

    /// <summary>凍結並提交一封郵件；伺服器接受之後寄件副本開始等待。</summary>
    public async Task<Frozen> SendAsync(string subject, MessageId? source = null, SubmissionReplyKind? replyKind = null, SendAction action = SendAction.Send)
    {
        Frozen frozen = await FreezeAsync(subject, source, replyKind, action);
        await SubmitAsync(frozen);
        return frozen;
    }

    public async Task<OutboxEntry> EntryAsync(SubmissionId submission) =>
        await Outbox.GetAsync(submission, Token) ?? throw new InvalidOperationException($"Submission {submission.Value} does not exist.");

    /// <summary>等到寄件副本成為 <paramref name="state"/>；每次檢查之間推進手動時鐘，讓等待與重試的時間到期。</summary>
    public Task WaitForCopyAsync(SubmissionId submission, SentCopyState state, TimeSpan? advance = null) =>
        WaitUntilAsync(async () => (await EntryAsync(submission)).Copy.State == state, $"sent copy of {submission.Value} to be {state}", advance ?? TimeSpan.FromSeconds(5));

    /// <summary>寄件副本記下的 UID；沒有時為 <see langword="null"/>。</summary>
    public async Task<long?> CopyUidAsync(SubmissionId submission) =>
        (await Sync.QueryAsync<long?>("SELECT copy_uid FROM submission WHERE id = @id", new { id = submission.Value })).Single();

    /// <summary>直接連到伺服器（不經過代理）列出資料夾中的郵件、它們的旗標、關鍵字與位元組，依 UID。</summary>
    public async Task<IReadOnlyList<ServerCopy>> ServerAsync(string folderPath = "Sent")
    {
        using ImapClient client = await Account.ConnectAsync(Token);
        IMailFolder folder = await client.GetFolderAsync(folderPath, Token);
        await folder.OpenAsync(FolderAccess.ReadOnly, Token);
        IList<UniqueId> all = await folder.SearchAsync(SearchQuery.All, Token);
        var result = new List<ServerCopy>();
        if (all.Count > 0)
        {
            foreach (IMessageSummary summary in await folder.FetchAsync(all, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags, Token))
            {
                using var bytes = new MemoryStream();
                using (Stream raw = await folder.GetStreamAsync(summary.UniqueId, string.Empty, Token))
                {
                    await raw.CopyToAsync(bytes, Token);
                }

                result.Add(new ServerCopy(
                    summary.UniqueId.Id,
                    summary.Envelope?.MessageId,
                    summary.Flags ?? MessageFlags.None,
                    new HashSet<string>(summary.Keywords, StringComparer.OrdinalIgnoreCase),
                    bytes.ToArray()));
            }
        }

        await client.DisconnectAsync(true, Token);
        return [.. result.OrderBy(copy => copy.Uid)];
    }

    /// <summary>另一個 IMAP 用戶端（或伺服器自己）在資料夾放一封郵件；傳回它的 UID。</summary>
    public async Task<uint> AppendAsOtherClientAsync(string folderPath, string messageId, string subject, byte[]? bytes = null)
    {
        MimeMessage message;
        if (bytes is not null)
        {
            message = MimeMessage.Load(new MemoryStream(bytes), Token);
        }
        else
        {
            message = new MimeMessage();
            message.From.Add(new MailboxAddress("Bob", "bob@example.org"));
            message.To.Add(new MailboxAddress("Me", Sender));
            message.Subject = subject;
            message.MessageId = messageId;
            message.Date = DateTimeOffset.UtcNow;
            message.Body = new TextPart("plain") { Text = "Source body" };
        }

        using ImapClient client = await Account.ConnectAsync(Token);
        IMailFolder folder = await client.GetFolderAsync(folderPath, Token);
        UniqueId? uid = await folder.AppendAsync(new AppendRequest(message, MessageFlags.Seen), Token);
        await client.DisconnectAsync(true, Token);
        message.Dispose();
        return uid?.Id ?? throw new InvalidOperationException("The server did not return APPENDUID.");
    }

    /// <summary>收件匣中一封別人寄來的郵件，同步之後傳回它在資料庫中的識別碼。</summary>
    public async Task<(MessageId Message, string MessageIdHeader, uint Uid)> ReceiveAsync(string subject)
    {
        string header = $"source-{Guid.NewGuid():N}@example.org";
        uint uid = await AppendAsOtherClientAsync("INBOX", header, subject);
        await SyncNowAsync();
        long id = await Sync.MessageIdOfAsync(header) ?? throw new InvalidOperationException("The source message was not synced.");
        return (new MessageId(id), header, uid);
    }

    /// <summary>這次測試期間執行者送出的 APPEND 命令數。</summary>
    public int Appends() => Sync.Commands().Count(command => command.StartsWith("APPEND ", StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        await StopActorAsync();
        Source.Dispose();
        Notifier.Dispose();
        await Smtp.DisposeAsync();
        await Sync.DisposeAsync();
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_gate)
        {
            _statuses.Add(status);
        }
    }

    /// <summary>凍結的寄送、它的 Message-ID（不含角括號）與快照的位元組。</summary>
    public sealed record Frozen(SubmissionId Submission, string MessageId, byte[] Snapshot);

    /// <summary>只轉換草稿的狀態（已提交、回到編輯中、寄出後刪除）的草稿參與者；草稿的內容不在這些測試的範圍。</summary>
    private sealed class DraftRows : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "editing", "submitted");

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "submitted", "editing");

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("DELETE FROM draft WHERE id = @id", new { id = draft.Value }, transaction.Transaction);

        private static void Transition(IWriteTransaction transaction, DraftId draft, string from, string to)
        {
            if (transaction.Connection.Execute("UPDATE draft SET state = @to WHERE id = @id AND state = @from", new { id = draft.Value, from, to }, transaction.Transaction) != 1)
            {
                throw new InvalidOperationException($"The draft is not {from}.");
            }
        }
    }
}
