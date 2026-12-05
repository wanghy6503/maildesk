using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Downloads;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Drafts;

/// <summary>伺服器草稿資料夾中的一封郵件。</summary>
/// <param name="Uid">UID。</param>
/// <param name="MessageId">Message-ID（不含角括號）。</param>
/// <param name="Revision">X-MailDesk-Draft-Revision 標頭；沒有時為 <see langword="null"/>。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Flags">旗標。</param>
/// <param name="Bcc">密件副本的位址，以逗號串接；沒有時是空字串。</param>
internal sealed record ServerDraft(uint Uid, string? MessageId, long? Revision, string? Subject, MessageFlags Flags, string Bcc);

/// <summary>
/// 草稿同步的整合測試環境：<see cref="SyncHarness"/> 的 Dovecot 帳號、故障注入代理與郵件資料庫，加上草稿儲存、草稿的變動通知、
/// 內容的下載與草稿同步的工作來源，以及帶著草稿同步的同步執行者（由這裡啟動與停止，不使用 <see cref="SyncHarness"/> 自己的執行者）。
/// 寫入草稿的方法與撰寫檢視一樣在本機操作的交易中寫入、提交之後發布變動，所以草稿同步立即被喚醒。
/// </summary>
internal sealed class DraftHarness : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private CancellationTokenSource? _stop;
    private Task? _run;
    private int _messages;

    private DraftHarness(SyncHarness sync)
    {
        Sync = sync;
        Drafts = new DraftStore(sync.Store, sync.Time);
        Feed = new DraftChangeFeed(NullLogger<DraftChangeFeed>.Instance);
        // 下載經由這裡啟動的執行者（不是 SyncHarness 自己的執行者）
        Downloader = new MessageContentDownloader(
            new ActorDownloadGateway(() => Actor),
            sync.Reader,
            sync.Writer,
            sync.Store,
            sync.Content,
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
            NullLogger<MessageContentDownloader>.Instance);
        var bodies = new StorageBodySource(sync.Reader, sync.Writer, sync.Store, sync.Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance);
        Source = new DraftSyncWorkSource(
            sync.Reader,
            sync.Writer,
            Drafts,
            Feed,
            new MessageAssembler(sync.Content),
            bodies,
            () => Downloader,
            sync.Content,
            sync.Time,
            NullLoggerFactory.Instance,
            System.Security.Cryptography.RandomNumberGenerator.Fill);
    }

    public SyncHarness Sync { get; }

    public DraftStore Drafts { get; }

    public DraftChangeFeed Feed { get; }

    public MessageContentDownloader Downloader { get; }

    public DraftSyncWorkSource Source { get; }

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

    public static async Task<DraftHarness> CreateAsync(DovecotFixture fixture, TimeProvider? time = null, string[]? hideCapabilities = null) =>
        new(await SyncHarness.CreateAsync(fixture, time: time, hideCapabilities: hideCapabilities));

    /// <summary>以新的實例啟動帶著草稿同步的同步執行者。</summary>
    public void StartActor()
    {
        Assert.Null(_run);
        _stop = new CancellationTokenSource();
        Actor = new AccountSyncActor(AccountId, Sync.Dependencies with { Outbound = [Source] }, Record);
        AccountSyncActor actor = Actor;
        CancellationToken stop = _stop.Token;
        _run = Task.Run(() => actor.RunAsync(stop), CancellationToken.None);
    }

    public async Task StopActorAsync()
    {
        if (_run is null)
        {
            return;
        }

        await _stop!.CancelAsync();
        Sync.Clock?.Advance(TimeSpan.FromSeconds(3));
        await _run.WaitAsync(SyncHarness.Timeout, Token);
        await Actor!.DisposeAsync();
        _stop.Dispose();
        _stop = null;
        _run = null;
    }

    /// <summary>啟動執行者並等第一次完成完整的一輪。</summary>
    public async Task StartAndSyncAsync()
    {
        StartActor();
        await WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the first completed sync");
    }

    /// <summary>要求立即同步，等它完成。</summary>
    public async Task SyncNowAsync()
    {
        Sync.Clock?.Advance(TimeSpan.FromSeconds(1));
        DateTimeOffset requestedAt = Sync.Time.GetUtcNow();
        Actor!.SyncNow();
        await WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt >= requestedAt, "a sync requested now");
    }

    public async Task<AccountSyncStatus> WaitForAsync(Func<AccountSyncStatus, bool> condition, string description)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (true)
        {
            if (Status is { } status && condition(status))
            {
                return status;
            }

            ThrowIfActorFailed();
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {Status}");
            await Task.Delay(20, Token);
        }
    }

    /// <summary>等待一個條件成立；手動時鐘時每次檢查之間推進 <paramref name="advance"/>。</summary>
    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description, TimeSpan? advance = null)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (!await condition())
        {
            ThrowIfActorFailed();
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {Status}");
            if (advance is { } step)
            {
                Sync.Clock?.Advance(step);
            }

            await Task.Delay(50, Token);
        }
    }

    /// <summary>
    /// 寫入一份已修改、沒有開著的新信（像撰寫檢視保存之後關閉），收件者 Bob、密件副本 Carol。
    /// </summary>
    public async Task<DraftId> CreateDraftAsync(string subject, string body, string? messageId = null, bool open = false)
    {
        string header = messageId ?? $"<draft-{Interlocked.Increment(ref _messages)}-{Guid.NewGuid():N}@example.com>";
        IdentityId identity = await IdentityAsync();
        DraftId draft = await WriteAsync(t => Drafts.Create(t, new NewDraft(AccountId, DraftKind.New, header, DraftFormat.Html)
        {
            Identity = identity,
            Addresses = Addresses,
            Subject = subject,
            Document = "{}",
        }));
        await WriteAsync(t =>
        {
            if (open)
            {
                DraftStore.Open(t, draft);
            }

            return Drafts.Save(t, draft, 1, Content(identity, subject, body), userModified: true);
        });
        return draft;
    }

    /// <summary>保存新的內容（修訂加一）。</summary>
    public async Task<long> SaveAsync(DraftId draft, string subject, string body)
    {
        IdentityId identity = await IdentityAsync();
        long revision = (await RowAsync(draft)).Revision;
        DraftSaveOutcome outcome = await WriteAsync(t => Drafts.Save(t, draft, revision, Content(identity, subject, body), userModified: true));
        Assert.Equal(DraftSaveStatus.Saved, outcome.Status);
        return outcome.Revision;
    }

    public Task<bool> OpenAsync(DraftId draft) => WriteAsync(t => DraftStore.Open(t, draft));

    /// <summary>
    /// 採用伺服器上其他用戶端建立的草稿（撰寫檢視的「繼續編輯」寫入的那一份）：沿用它的 Message-ID，伺服器副本記為那一份、視為已同步。
    /// </summary>
    public async Task<DraftId> AdoptAsync(string messageId, DraftRemoteCopy copy)
    {
        IdentityId identity = await IdentityAsync();
        return await WriteAsync(t => Drafts.Create(t, new NewDraft(AccountId, DraftKind.New, messageId, DraftFormat.Html)
        {
            Identity = identity,
            Addresses = Addresses,
            Subject = "Started elsewhere",
            ImportHtml = "<p>Remote body</p>",
            RemoteCopy = copy,
        }));
    }

    /// <summary>使用者指定資料夾的用途（一般表示取消指定）。</summary>
    public Task<bool> AssignRoleAsync(FolderId folder, CollectionRole role) =>
        WriteAsync(t =>
        {
            Sync.Store.AssignRole(t, folder, role);
            return true;
        });

    public Task<DraftCloseResult> CloseAsync(DraftId draft) => WriteAsync(t => Drafts.Close(t, draft));

    public Task<bool> DiscardAsync(DraftId draft) => WriteAsync(t => Drafts.Discard(t, draft));

    /// <summary>草稿凍結成寄送，接著提交成功（寄送的狀態機在同一個交易中對草稿做的兩件事）。</summary>
    public async Task SubmitAndSendAsync(DraftId draft)
    {
        await WriteAsync(t =>
        {
            Drafts.MarkSubmitted(t, draft);
            return true;
        });
        await WriteAsync(t =>
        {
            Drafts.CompleteSent(t, draft);
            return true;
        });
    }

    /// <summary>草稿的同步欄位；草稿已不存在時為 <see langword="null"/>。</summary>
    public Task<DraftSyncRow?> FindRowAsync(DraftId draft) =>
        Sync.Reader.ReadAsync((connection, transaction) => DraftSyncStore.ReadRow(connection, transaction, draft), Token);

    public async Task<DraftSyncRow> RowAsync(DraftId draft) => await FindRowAsync(draft) ?? throw new InvalidOperationException($"Draft {draft.Value} does not exist.");

    public Task<IReadOnlyList<DraftSyncRow>> RowsAsync() =>
        Sync.Reader.ReadAsync((connection, transaction) => DraftSyncStore.ReadRows(connection, transaction, AccountId), Token);

    public Task<DraftEditState?> StateAsync(DraftId draft) =>
        Sync.Reader.ReadAsync((connection, transaction) => DraftReader.ReadState(connection, transaction, draft), Token);

    /// <summary>等到草稿的修訂已同步（記錄的副本就是目前的修訂）。</summary>
    public Task WaitForSyncedAsync(DraftId draft, TimeSpan? advance = null) =>
        WaitUntilAsync(
            async () => await FindRowAsync(draft) is { RemoteState: "synced", Record: not null } row && row.SyncedRevision == row.Revision,
            $"draft {draft.Value} to be synced",
            advance);

    /// <summary>等到帳號沒有任何墓碑（伺服器副本的刪除都完成、也被同步確認）。</summary>
    public Task WaitForNoTombstonesAsync(TimeSpan? advance = null) =>
        WaitUntilAsync(async () => !(await RowsAsync()).Any(row => row.IsTombstone), "every tombstone to complete", advance);

    /// <summary>直接連到伺服器（不經過代理）列出資料夾中的郵件與它們的 Message-ID、修訂與主旨。</summary>
    public Task<IReadOnlyList<ServerDraft>> ServerAsync(string folderPath = "Drafts") => ServerCopiesAsync(Account, folderPath);

    /// <summary>直接連到伺服器（不經過代理）列出帳號的資料夾中的郵件與它們的 Message-ID、修訂與主旨，依 UID。</summary>
    public static async Task<IReadOnlyList<ServerDraft>> ServerCopiesAsync(ImapTestAccount account, string folderPath)
    {
        using ImapClient client = await account.ConnectAsync(Token);
        IMailFolder folder = await client.GetFolderAsync(folderPath, Token);
        await folder.OpenAsync(FolderAccess.ReadOnly, Token);
        IList<UniqueId> all = await folder.SearchAsync(SearchQuery.All, Token);
        var result = new List<ServerDraft>();
        if (all.Count > 0)
        {
            var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags)
            {
                Headers = new HeaderSet([DraftSyncRules.RevisionHeader]),
            };
            foreach (IMessageSummary summary in await folder.FetchAsync(all, request, Token))
            {
                string? revision = summary.Headers?[DraftSyncRules.RevisionHeader];
                result.Add(new ServerDraft(
                    summary.UniqueId.Id,
                    summary.Envelope?.MessageId,
                    revision is null ? null : long.Parse(revision.Trim(), CultureInfo.InvariantCulture),
                    summary.Envelope?.Subject,
                    summary.Flags ?? MessageFlags.None,
                    string.Join(",", summary.Envelope?.Bcc.Mailboxes.Select(mailbox => mailbox.Address) ?? [])));
            }
        }

        await client.DisconnectAsync(true, Token);
        return [.. result.OrderBy(draft => draft.Uid)];
    }

    /// <summary>另一個 IMAP 用戶端在資料夾附加一封郵件（例如同一份草稿的新版本，或寄出的郵件）。</summary>
    public async Task<UniqueId> AppendAsOtherClientAsync(string messageId, string subject, string body, string folderPath = "Drafts", bool draft = true)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Me", Account.UserName));
        message.To.Add(new MailboxAddress("Dave", "dave@example.org"));
        message.Subject = subject;
        message.MessageId = messageId.Trim('<', '>');
        message.Date = DateTimeOffset.UtcNow;
        message.Body = new TextPart("html") { Text = $"<p>{body}</p>" };
        using ImapClient client = await Account.ConnectAsync(Token);
        IMailFolder folder = await client.GetFolderAsync(folderPath, Token);
        UniqueId? uid = await folder.AppendAsync(new AppendRequest(message, draft ? MessageFlags.Seen | MessageFlags.Draft : MessageFlags.Seen), Token);
        await client.DisconnectAsync(true, Token);
        return uid ?? throw new InvalidOperationException("The server did not return APPENDUID.");
    }

    /// <summary>另一個 IMAP 用戶端刪除資料夾中的郵件（標記刪除並只清除這些 UID）。</summary>
    public async Task DeleteAsOtherClientAsync(IReadOnlyList<uint> uids, string folderPath = "Drafts")
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(Account, Token);
        await seeder.ExpungeAsync(folderPath, [.. uids.Select(uid => new UniqueId(uid))], Token);
    }

    /// <summary>草稿資料夾在本機的計數：(討論串數, 未讀討論串數)。</summary>
    public async Task<long> DraftsFolderThreadsAsync() =>
        (await Sync.QueryAsync<long>("SELECT thread_count FROM folder WHERE account_id = @Account AND role = 'drafts'", new { Account = AccountId.Value })).Single();

    public async ValueTask DisposeAsync()
    {
        await StopActorAsync();
        Source.Dispose();
        await Sync.DisposeAsync();
    }

    private static DraftAddresses Addresses => new([new EmailAddress("Bob", "bob@example.org")], [], [new EmailAddress("Carol", "carol@example.net")]);

    private static DraftContent Content(IdentityId identity, string subject, string body) =>
        new(identity, Addresses, subject, DraftFormat.Html, "{}", $"<p>{body}</p>", body);

    private async Task<IdentityId> IdentityAsync() =>
        new((await Sync.QueryAsync<long>("SELECT id FROM identity WHERE account_id = @Account AND is_account = 1", new { Account = AccountId.Value })).Single());

    /// <summary>在本機操作的寫入交易中寫入，提交之後發布草稿的變動（與撰寫檢視的寫入相同）。</summary>
    private async Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work)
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
        Feed.Publish(changes);
        return result;
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_gate)
        {
            _statuses.Add(status);
        }
    }

    private void ThrowIfActorFailed()
    {
        if (_run is { IsFaulted: true } run)
        {
            throw new InvalidOperationException("The sync actor failed unexpectedly.", run.Exception);
        }
    }
}
