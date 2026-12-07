using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.LocalArchive;

/// <summary>伺服器資料夾中的一封郵件。</summary>
/// <param name="Uid">UID。</param>
/// <param name="MessageId">Message-ID（不含角括號）。</param>
/// <param name="Flags">系統旗標。</param>
/// <param name="InternalDate">伺服器上的接收時間。</param>
/// <param name="Bytes">伺服器保存的完整位元組。</param>
internal sealed record ServerMessageCopy(uint Uid, string? MessageId, MessageFlags Flags, DateTimeOffset? InternalDate, byte[] Bytes);

/// <summary>
/// 本機封存的整合測試環境：<see cref="SyncHarness"/> 的 Dovecot 帳號、故障注入代理（可選的命令改寫中繼）與郵件資料庫，
/// 以手動時鐘計時；同一個資料庫中的本機封存（匯入服務）、上傳（狀態機、工作來源、入口與活動明細），
/// 以及帶著上傳工作、內容參照包含本機封存的同步執行者（由這裡啟動與停止）。
/// </summary>
internal sealed class LocalArchiveHarness : IAsyncDisposable
{
    public static readonly LocalArchiveNames Names = new("Local archive", "Imported");

    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private CancellationTokenSource? _stop;
    private Task? _run;

    private LocalArchiveHarness(SyncHarness sync, ManualClock clock)
    {
        Sync = sync;
        Clock = clock;
        Archive = new LocalArchiveService(sync.Writer, sync.Reader, sync.Store, sync.Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<LocalArchiveService>.Instance);
        UploadStore = new ArchiveUploadStore(clock);
        Source = new ArchiveUploadWorkSource(sync.Reader, sync.Writer, UploadStore, sync.Content, clock, NullLoggerFactory.Instance);
        Uploads = new ArchiveUploadService(sync.Reader, sync.Writer, UploadStore, Source, NullLogger<ArchiveUploadService>.Instance);
        Activity = new ArchiveUploadActivity(
            new OperationActivity(sync.Writer, new StorageOperationReader(sync.Reader), sync.Operations, sync.Writer, NullLogger<OperationActivity>.Instance),
            sync.Reader,
            sync.Writer,
            UploadStore,
            Source);
    }

    public SyncHarness Sync { get; }

    public ManualClock Clock { get; }

    public LocalArchiveService Archive { get; }

    public ArchiveUploadStore UploadStore { get; }

    public ArchiveUploadWorkSource Source { get; }

    public ArchiveUploadService Uploads { get; }

    public ArchiveUploadActivity Activity { get; }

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

    public static async Task<LocalArchiveHarness> CreateAsync(DovecotFixture fixture, bool withRewriter = false)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        return new(await SyncHarness.CreateAsync(fixture, time: clock, withRewriter: withRewriter), clock);
    }

    /// <summary>以新的實例啟動帶著上傳工作的同步執行者，等第一次完成完整的一輪。</summary>
    public async Task StartAndSyncAsync()
    {
        Assert.Null(_run);
        _stop = new CancellationTokenSource();
        var actor = new AccountSyncActor(
            AccountId,
            Sync.Dependencies with { Outbound = [Source], ContentSources = [.. Sync.Dependencies.ContentSources, new LocalArchiveContentSource()] },
            Record);
        CancellationToken stop = _stop.Token;
        Actor = actor;
        _run = Task.Run(() => actor.RunAsync(stop), CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(Status is { State: AccountSyncState.Synced, LastFullRoundCompletedAt: not null }), "the first completed sync");
    }

    public AccountSyncActor? Actor { get; private set; }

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

    /// <summary>把 EML 的位元組匯入本機封存（第一次匯入時建立它），每一封都必須匯入成功。</summary>
    public async Task<IReadOnlyList<MessageId>> ImportAsync(params byte[][] files)
    {
        ArchiveImportResult result = await Archive.ImportAsync(
            [.. files.Select((bytes, index) => ArchiveImportItem.FromContent($"message-{index}.eml", bytes))],
            null,
            Names,
            cancellationToken: Token);
        Assert.All(result.Items, item => Assert.Equal(ArchiveImportOutcome.Imported, item.Outcome));
        return [.. result.Items.Select(item => item.Message!.Value)];
    }

    /// <summary>要求的上傳的狀態，依建立的順序。</summary>
    public Task<List<string>> UploadStatesAsync(long request) =>
        Sync.QueryAsync<string>("SELECT state FROM archive_upload WHERE request_id = @request ORDER BY id", new { request });

    /// <summary>等到要求中所有的上傳都成為 <paramref name="state"/>；每次檢查之間推進手動時鐘，讓重試的時間到期。</summary>
    public Task WaitForUploadsAsync(long request, string state, TimeSpan? advance = null) =>
        WaitUntilAsync(async () => (await UploadStatesAsync(request)).All(value => value == state), $"uploads of request {request} to be {state}", advance ?? TimeSpan.FromSeconds(5));

    /// <summary>直接連到伺服器（不經過代理）列出資料夾中的郵件、它們的旗標、接收時間與位元組，依 UID。</summary>
    public async Task<IReadOnlyList<ServerMessageCopy>> ServerAsync(string folderPath = "INBOX")
    {
        using ImapClient client = await Sync.Account.ConnectAsync(Token);
        IMailFolder folder = await client.GetFolderAsync(folderPath, Token);
        await folder.OpenAsync(FolderAccess.ReadOnly, Token);
        IList<UniqueId> all = await folder.SearchAsync(SearchQuery.All, Token);
        var result = new List<ServerMessageCopy>();
        if (all.Count > 0)
        {
            foreach (IMessageSummary summary in await folder.FetchAsync(all, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate, Token))
            {
                using var bytes = new MemoryStream();
                using (Stream raw = await folder.GetStreamAsync(summary.UniqueId, string.Empty, Token))
                {
                    await raw.CopyToAsync(bytes, Token);
                }

                result.Add(new ServerMessageCopy(summary.UniqueId.Id, summary.Envelope?.MessageId, summary.Flags ?? MessageFlags.None, summary.InternalDate, bytes.ToArray()));
            }
        }

        await client.DisconnectAsync(true, Token);
        return [.. result.OrderBy(copy => copy.Uid)];
    }

    /// <summary>伺服器上所有資料夾的郵件數。</summary>
    public async Task<int> ServerMessageCountAsync()
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(Sync.Account, Token);
        int count = 0;
        foreach (string path in new[] { "INBOX", "Archive", "Sent", "Drafts", "Junk", "Trash" })
        {
            count += (await seeder.GetFolderStateAsync(path, Token)).Messages.Count;
        }

        return count;
    }

    /// <summary>這次測試期間執行者送出的 APPEND 命令數。</summary>
    public int Appends() => Sync.Commands().Count(command => command.StartsWith("APPEND ", StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        await StopActorAsync();
        Activity.Dispose();
        await Sync.DisposeAsync();
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_gate)
        {
            _statuses.Add(status);
        }
    }
}
