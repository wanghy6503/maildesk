using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;
using SearchQuery = MailKit.Search.SearchQuery;

namespace MailDesk.Infrastructure.Tests.RemoteSearch;

/// <summary>
/// 搜尋清單的遠端狀態：每個帳號的狀態與原因、每次帶回 200 封與再找下一段、錯誤的分類、取消，以及世代過期的狀態被丟棄。
/// 帳號的同步執行者以假的入口代替（對伺服器的行為由整合測試驗證）；本機的資料庫、清單與遠端搜尋的協調都是真的。
/// </summary>
public sealed class RemoteSearchStatusTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly LocalSearchFixture _fixture = new();
    private readonly FakeSyncService _sync = new();
    private readonly FakeGateway _gateway = new();
    private readonly FakeContent _content = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Each_account_reports_its_remote_state_and_the_reason_when_the_search_does_not_run()
    {
        (AccountId synced, FolderId inbox) = await AccountAsync("a@example.com");
        (AccountId offline, _) = await AccountAsync("b@example.com");
        (AccountId disabled, _) = await AccountAsync("c@example.com");
        (AccountId neverStarted, _) = await AccountAsync("d@example.com");
        _sync.States[synced] = AccountSyncState.Synced;
        _sync.States[offline] = AccountSyncState.Offline;
        _sync.States[disabled] = AccountSyncState.Disabled;
        _gateway.Hits = (account, folder) => account == synced && folder == inbox ? [7, 5] : [];

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus status = await WaitAsync(query, s => s.Remote.Count == 4 && s.Remote[0].State == RemoteSearchState.Completed);

        Assert.Equal(
            [
                new RemoteSearchStatus(synced, RemoteSearchState.Completed, 2, false, RemoteSearchReason.None),
                new RemoteSearchStatus(offline, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NeedsConnection),
                new RemoteSearchStatus(disabled, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NotSyncing),
                new RemoteSearchStatus(neverStarted, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NotSyncing),
            ],
            status.Remote);
        Assert.Equal(query.Generation, status.Generation);
        Assert.All(_gateway.Calls, call => Assert.Equal(synced, call.Account));
    }

    [Fact]
    public async Task The_local_archive_has_no_server_to_search_and_reports_no_remote_state()
    {
        (AccountId synced, FolderId inbox) = await AccountAsync("a@example.com");
        _sync.States[synced] = AccountSyncState.Synced;
        await _fixture.WriteAsync(t => _fixture.Store.EnsureLocalArchive(t, "Archive", "Imported"));
        _gateway.Hits = (account, folder) => account == synced && folder == inbox ? [7] : [];

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }]);

        Assert.Equal([synced], status.Remote.Select(remote => remote.Account));
        Assert.All(_gateway.Calls, call => Assert.Equal(synced, call.Account));
    }

    [Fact]
    public async Task A_query_with_only_local_conditions_is_answered_locally_without_any_remote_command()
    {
        (AccountId account, _) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("is:unread after:2026-01-01"));
        SearchListStatus status = await WaitAsync(query, s => s.Remote.Count == 1);

        Assert.Equal([new RemoteSearchStatus(account, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.LocalConditionsOnly)], status.Remote);
        Assert.Empty(_gateway.Calls);
    }

    [Fact]
    public async Task At_most_200_hits_that_need_work_are_brought_in_and_the_next_200_on_request()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;

        // 本機已有內文的兩封不必帶回；只有標頭的一封要下載內文
        StoredMessage withBody = await _fixture.DeliverAsync(account, inbox, new SearchMessage("hello one") { Body = "body" });
        StoredMessage alsoWithBody = await _fixture.DeliverAsync(account, inbox, new SearchMessage("hello two") { Body = "body" });
        StoredMessage headersOnly = await _fixture.DeliverAsync(account, inbox, new SearchMessage("hello three"));
        uint[] local = [.. new[] { withBody, alsoWithBody, headersOnly }.Select(m => (uint)_fixture.Uid(m.Id, inbox))];
        _gateway.Hits = (_, _) => [.. local, .. Enumerable.Range(1000, 450).Select(uid => (uint)uid)];
        _gateway.Local = local.Zip([withBody.Id, alsoWithBody.Id, headersOnly.Id]).ToDictionary(pair => pair.First, pair => pair.Second);

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus first = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }]);

        Assert.Equal(new RemoteSearchStatus(account, RemoteSearchState.Completed, 200, true, RemoteSearchReason.None), first.Remote[0]);
        Assert.Equal([.. Enumerable.Range(1250, 200).Select(uid => (uint)uid).OrderDescending()], Assert.Single(_gateway.BringIns).Uids);

        query.SearchServerForMore(account);
        SearchListStatus second = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed, Fetched: 400 }]);
        Assert.True(second.Remote[0].HasMore);
        Assert.Equal([.. Enumerable.Range(1050, 200).Select(uid => (uint)uid).OrderDescending()], _gateway.BringIns[1].Uids);

        query.SearchServerForMore(account);
        SearchListStatus third = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed, Fetched: 451 }]);
        Assert.False(third.Remote[0].HasMore);
        Assert.Equal([.. Enumerable.Range(1000, 50).Select(uid => (uint)uid).OrderDescending(), local[2]], _gateway.BringIns[2].Uids);
        Assert.Equal([headersOnly.Id], _content.Requested.Single());

        // 沒有更多時不做任何事
        query.SearchServerForMore(account);
        Assert.Equal(3, _gateway.BringIns.Count);
    }

    [Fact]
    public async Task A_server_without_the_utf8_charset_is_reported_as_not_supported_and_the_local_results_stay()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;
        StoredMessage local = await _fixture.DeliverAsync(account, inbox, new SearchMessage("報價單") { Body = "內文" });
        await FolderAsync(account, "Work");
        _gateway.SearchFailure = new MailErrorException(new MailError(MailErrorReason.CommandRejected, "SEARCH NO [BADCHARSET]"));

        using ISearchThreadListQuery query = (ISearchThreadListQuery)CreateSource().Open(LocalSearchFixture.Everywhere("報價單"));
        ThreadListPage page = await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.NotRun }]);

        Assert.Equal([local.Thread], page.Items.Select(item => item.Id));
        Assert.Equal(SearchResultState.Completed, status.State);
        Assert.Equal(new RemoteSearchStatus(account, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NotSupported), status.Remote[0]);

        // 第二個資料夾不再搜尋：這個帳號停止遠端搜尋
        Assert.Equal([inbox], _gateway.Calls.Select(call => call.Folder));
    }

    [Theory]
    [InlineData(MailErrorReason.ConnectionLost, RemoteSearchReason.NeedsConnection)]
    [InlineData(MailErrorReason.ServerUnavailable, RemoteSearchReason.NeedsConnection)]
    [InlineData(MailErrorReason.Unreachable, RemoteSearchReason.NeedsConnection)]
    [InlineData(MailErrorReason.CredentialRejected, RemoteSearchReason.NotSyncing)]
    [InlineData(MailErrorReason.AccessBlocked, RemoteSearchReason.NotSyncing)]
    [InlineData(MailErrorReason.ServerFailure, RemoteSearchReason.Failed)]
    [InlineData(MailErrorReason.CommandRejected, RemoteSearchReason.Failed)]
    [InlineData(MailErrorReason.FolderMissing, RemoteSearchReason.Failed)]
    public async Task Remote_failures_are_reported_by_their_category(MailErrorReason reason, RemoteSearchReason expected)
    {
        (AccountId account, _) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;
        _gateway.SearchFailure = new MailErrorException(new MailError(reason, "SEARCH test"));

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.NotRun }]);

        Assert.Equal(expected, status.Remote[0].Reason);
    }

    [Fact]
    public async Task An_account_level_problem_while_downloading_bodies_is_reported_with_what_was_already_brought_in()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;
        StoredMessage headersOnly = await _fixture.DeliverAsync(account, inbox, new SearchMessage("hello"));
        uint uid = (uint)_fixture.Uid(headersOnly.Id, inbox);
        _gateway.Hits = (_, _) => [uid, 900, 901];
        _gateway.Local = new Dictionary<uint, MessageId> { [uid] = headersOnly.Id };
        _content.Outcome = ContentOutcome.NeedsConnection;

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.NotRun }]);

        Assert.Equal(new RemoteSearchStatus(account, RemoteSearchState.NotRun, 2, false, RemoteSearchReason.NeedsConnection), status.Remote[0]);
    }

    [Fact]
    public async Task Leaving_the_search_cancels_the_remote_search_and_nothing_more_is_fetched_or_reported()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("a@example.com");
        FolderId work = await FolderAsync(account, "Work");
        _sync.States[account] = AccountSyncState.Synced;
        var release = new TaskCompletionSource();
        _gateway.Block = release.Task;
        _gateway.Hits = (_, _) => [3, 2, 1];

        ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Searching }]);
        await _gateway.Started.WaitAsync(Timeout, LocalSearchFixture.Token);
        var after = new List<SearchListStatus>();
        query.StatusChanged += (_, status) => after.Add(status);

        query.Dispose();
        release.SetResult();
        await _gateway.Finished.WaitAsync(Timeout, LocalSearchFixture.Token);
        await SettleBackgroundAsync();

        // 搜尋中的資料夾的命令送出前已經取消；之後的資料夾不搜尋、沒有抓取與下載，也不再送出狀態
        (AccountId Account, FolderId Folder, SearchQuery Query, CancellationToken Token) call = Assert.Single(_gateway.Calls);
        Assert.Equal(inbox, call.Folder);
        Assert.True(call.Token.IsCancellationRequested);
        Assert.Empty(_gateway.BringIns);
        Assert.Empty(_content.Requested);
        Assert.Empty(after);
        Assert.DoesNotContain(_gateway.Calls, c => c.Folder == work);
    }

    [Fact]
    public async Task Remote_states_of_an_old_generation_are_dropped_after_the_query_changes()
    {
        (AccountId account, _) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;
        var release = new TaskCompletionSource();
        _gateway.Block = release.Task;
        _gateway.Hits = (_, _) => [9];

        // 舊查詢的命令已經送出：不理會取消，照常完成
        _gateway.IgnoreCancellation = true;
        ThreadListSource source = CreateSource();

        ISearchThreadListQuery old = (ISearchThreadListQuery)source.Open(LocalSearchFixture.Everywhere("hello"));
        await old.LoadMoreAsync(100, LocalSearchFixture.Token);
        await _gateway.Started.WaitAsync(Timeout, LocalSearchFixture.Token);
        var oldStatuses = new List<SearchListStatus>();
        old.StatusChanged += (_, status) => oldStatuses.Add(status);
        old.Dispose();

        // 新的查詢不需要遠端（只有本機條件）；舊的遠端搜尋在之後才結束
        using var current = (ISearchThreadListQuery)source.Open(LocalSearchFixture.Everywhere("is:unread"));
        await current.LoadMoreAsync(100, LocalSearchFixture.Token);
        SearchListStatus status = await WaitAsync(current, s => s.Remote.Count == 1);
        release.SetResult();
        await _gateway.Finished.WaitAsync(Timeout, LocalSearchFixture.Token);
        await SettleBackgroundAsync();

        Assert.True(status.Generation > old.Generation);
        Assert.Equal([new RemoteSearchStatus(account, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.LocalConditionsOnly)], current.Status.Remote);
        Assert.Empty(oldStatuses);
        Assert.Empty(_gateway.BringIns);
    }

    [Fact]
    public async Task A_local_requery_keeps_the_latest_remote_state()
    {
        (AccountId account, FolderId inbox) = await AccountAsync("a@example.com");
        _sync.States[account] = AccountSyncState.Synced;
        _gateway.Hits = (_, _) => [5];

        using ISearchThreadListQuery query = await OpenAsync(LocalSearchFixture.Everywhere("hello"));
        SearchListStatus remote = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }]);
        await _fixture.DeliverAsync(account, inbox, new SearchMessage("hello again") { Body = "x" });
        _fixture.Settle();

        SearchListStatus requeried = await WaitAsync(query, s => s.Coverage?.MessageCount == 1);
        Assert.Equal(remote.Remote, requeried.Remote);
    }

    private ThreadListSource CreateSource() =>
        new(_fixture.Reader, _fixture.Storage, _fixture.Time, NullLogger<ThreadListSource>.Instance, _fixture.Normalizer, _fixture.IndexStatus)
        {
            RemoteSearch = new RemoteSearchCoordinator(
                _fixture.Reader,
                _sync,
                _gateway,
                _content,
                _fixture.Normalizer,
                _fixture.Time,
                NullLogger<RemoteSearchCoordinator>.Instance),
        };

    private async Task<ISearchThreadListQuery> OpenAsync(MailboxView view)
    {
        var query = (ISearchThreadListQuery)CreateSource().Open(view);
        await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        return query;
    }

    /// <summary>新增帳號、它的收件匣與收件匣的同步檢查點（世代 1、回補已完成）。</summary>
    private async Task<(AccountId Account, FolderId Inbox)> AccountAsync(string address)
    {
        (AccountId account, FolderId inbox) = await _fixture.AccountAsync(address, address);
        await CheckpointAsync(inbox);
        return (account, inbox);
    }

    private async Task<FolderId> FolderAsync(AccountId account, string path)
    {
        FolderId folder = await _fixture.CollectionAsync(account, path);
        await CheckpointAsync(folder);
        return folder;
    }

    private Task CheckpointAsync(FolderId folder) =>
        _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, folder, new SyncCheckpoint(1, 10_000, 1, null, null)));

    /// <summary>
    /// 「之後沒有再做任何事」的檢查之前，給背景的工作一段時間：做錯時接下來的命令會在這段時間內出現。
    /// 只用於否定的檢查，所以時間不足只會讓錯誤沒被發現，不會讓正確的實作失敗。
    /// </summary>
    private static Task SettleBackgroundAsync() => Task.Delay(TimeSpan.FromMilliseconds(300), LocalSearchFixture.Token);

    /// <summary>等待符合條件的狀態（包括目前的狀態）。</summary>
    private static async Task<SearchListStatus> WaitAsync(ISearchThreadListQuery query, Func<SearchListStatus, bool> condition)
    {
        var reached = new TaskCompletionSource<SearchListStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, SearchListStatus status)
        {
            if (condition(status))
            {
                reached.TrySetResult(status);
            }
        }

        query.StatusChanged += OnChanged;
        try
        {
            if (condition(query.Status))
            {
                return query.Status;
            }

            return await reached.Task.WaitAsync(Timeout, LocalSearchFixture.Token);
        }
        finally
        {
            query.StatusChanged -= OnChanged;
        }
    }

    /// <summary>每個帳號的同步狀態由測試指定；沒有指定的帳號沒有同步執行者。</summary>
    private sealed class FakeSyncService : IMailSyncService
    {
        public Dictionary<AccountId, AccountSyncState> States { get; } = [];

        public IReadOnlyList<AccountSyncStatus> Statuses => [.. States.Select(pair => new AccountSyncStatus { Account = pair.Key, State = pair.Value })];

        public AccountSyncStatus? StatusOf(AccountId account) =>
            States.TryGetValue(account, out AccountSyncState state) ? new AccountSyncStatus { Account = account, State = state } : null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => new Nothing();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void SyncNow(AccountId account)
        {
        }

        public void Retry(AccountId account)
        {
        }

        public void SettingsChanged(AccountId account)
        {
        }

        public void SystemResumed()
        {
        }

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// 假的同步執行者入口：搜尋傳回 <see cref="Hits"/>（可以先等 <see cref="Block"/>，之後在命令開始前檢查取消，與執行者相同），
    /// 帶回時本機已有的 UID 傳回它的郵件，其餘當作寫入了一封新郵件（識別碼不在資料庫中）。
    /// </summary>
    private sealed class FakeGateway : IRemoteSearchGateway
    {
        private readonly Lock _gate = new();
        private readonly List<(AccountId, FolderId, SearchQuery, CancellationToken)> _calls = [];
        private readonly List<(FolderId Folder, uint[] Uids)> _bringIns = [];
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<AccountId, FolderId, uint[]> Hits { get; set; } = (_, _) => [];

        public Dictionary<uint, MessageId> Local { get; set; } = [];

        public MailErrorException? SearchFailure { get; set; }

        public Task Block { get; set; } = Task.CompletedTask;

        public bool IgnoreCancellation { get; set; }

        public Task Started => _started.Task;

        public Task Finished => _finished.Task;

        public IReadOnlyList<(AccountId Account, FolderId Folder, SearchQuery Query, CancellationToken Token)> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public IReadOnlyList<(FolderId Folder, uint[] Uids)> BringIns
        {
            get
            {
                lock (_gate)
                {
                    return [.. _bringIns];
                }
            }
        }

        public async Task<RemoteFolderHits> SearchAsync(AccountId account, FolderId folder, SearchQuery query, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _calls.Add((account, folder, query, cancellationToken));
            }

            _started.TrySetResult();
            try
            {
                await Block;
                if (!IgnoreCancellation)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return SearchFailure is { } failure ? throw failure : new RemoteFolderHits(1, Hits(account, folder));
            }
            finally
            {
                _finished.TrySetResult();
            }
        }

        public Task<RemoteBringInResult> BringInAsync(AccountId account, FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
        {
            if (!IgnoreCancellation)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            lock (_gate)
            {
                _bringIns.Add((folder, [.. uids]));
            }

            MessageId[] written = [.. uids.Where(uid => !Local.ContainsKey(uid)).Select(uid => new MessageId(1_000_000 + uid))];
            MessageId[] messages = [.. uids.Select(uid => Local.TryGetValue(uid, out MessageId local) ? local : new MessageId(1_000_000 + uid))];
            return Task.FromResult(new RemoteBringInResult(messages, written));
        }
    }

    /// <summary>假的內文下載：記錄每次請求，每封郵件都以 <see cref="Outcome"/> 結束。</summary>
    private sealed class FakeContent : IMessageContentService
    {
        private readonly Lock _gate = new();
        private readonly List<IReadOnlyList<MessageId>> _requested = [];

        public ContentOutcome Outcome { get; set; } = ContentOutcome.Completed;

        public IReadOnlyList<IReadOnlyList<MessageId>> Requested
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requested];
                }
            }
        }

        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _requested.Add([.. request.Messages]);
            }

            return Task.FromResult<IReadOnlyList<MessageContentResult>>([.. request.Messages.Select(message => new MessageContentResult(message, Outcome))]);
        }

        public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
