using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Downloads;
using MailDesk.Integration.Tests.Sync;
using MailKit.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.RemoteSearch;

/// <summary>
/// 以 <see cref="SyncHarness"/> 的同步執行者、郵件資料庫與下載組成搜尋的清單與遠端搜尋（不修改同步的測試輔助類別）：
/// 遠端搜尋的命令在執行者的命令連線上，內文的下載在它的下載連線上，帳號的狀態取自執行者最近發布的狀態。
/// </summary>
internal static class RemoteSearchIntegration
{
    public static readonly TimeSpan Timeout = SyncHarness.Timeout;

    /// <summary>有遠端搜尋的清單來源。</summary>
    public static ThreadListSource SourceWithRemote(SyncHarness harness) =>
        new(harness.Reader, harness.Writer, harness.Time, NullLogger<ThreadListSource>.Instance)
        {
            RemoteSearch = new RemoteSearchCoordinator(
                harness.Reader,
                new HarnessSync(harness),
                new ActorRemoteSearchGateway(() => harness.Actor),
                DownloadIntegration.Downloader(harness),
                NoSearchTextNormalizer.Instance,
                harness.Time,
                NullLogger<RemoteSearchCoordinator>.Instance),
        };

    /// <summary>只有本機搜尋的清單來源（確認本機查詢自己看得到什麼）。</summary>
    public static ThreadListSource LocalOnly(SyncHarness harness) =>
        new(harness.Reader, harness.Writer, harness.Time, NullLogger<ThreadListSource>.Instance);

    public static MailboxView Everywhere(string query) => new(MailboxViewKind.AllMail) { SearchText = query };

    /// <summary>開啟搜尋並載入第一頁（遠端搜尋在第一頁完成之後開始）。</summary>
    public static async Task<(ISearchThreadListQuery Query, ThreadListPage FirstPage)> OpenAsync(ThreadListSource source, MailboxView view)
    {
        var query = (ISearchThreadListQuery)source.Open(view);
        ThreadListPage page = await query.LoadMoreAsync(100, TestContext.Current.CancellationToken);
        return (query, page);
    }

    /// <summary>本機查詢現在找到的討論串。</summary>
    public static async Task<IReadOnlyList<ThreadId>> LocalResultsAsync(SyncHarness harness, string query)
    {
        (ISearchThreadListQuery search, ThreadListPage page) = await OpenAsync(LocalOnly(harness), Everywhere(query));
        using (search)
        {
            Assert.Equal(SearchResultState.Completed, search.Status.State);
            return [.. page.Items.Select(item => item.Id)];
        }
    }

    /// <summary>等待符合條件的狀態（包括目前的狀態）。</summary>
    public static async Task<SearchListStatus> WaitAsync(ISearchThreadListQuery query, Func<SearchListStatus, bool> condition, string description)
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

            Task finished = await Task.WhenAny(reached.Task, Task.Delay(Timeout, TestContext.Current.CancellationToken));
            Assert.True(finished == reached.Task, $"Timed out waiting for {description}; last status: {string.Join(", ", query.Status.Remote)}");
            return await reached.Task;
        }
        finally
        {
            query.StatusChanged -= OnChanged;
        }
    }

    /// <summary>郵件的 Message-ID（不含角括號）對應的討論串。</summary>
    public static async Task<ThreadId> ThreadOfAsync(SyncHarness harness, string headerMessageId) =>
        new((await harness.QueryAsync<long>("SELECT thread_id FROM message WHERE header_message_id = @Header", new { Header = headerMessageId })).Single());

    /// <summary>帳號的狀態取自同步執行者最近發布的狀態，與監督者提供給介面的相同。</summary>
    private sealed class HarnessSync(SyncHarness harness) : IMailSyncService
    {
        public IReadOnlyList<AccountSyncStatus> Statuses => harness.Status is { } status ? [status] : [];

        public AccountSyncStatus? StatusOf(AccountId account) => account == harness.AccountId ? harness.Status : null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => throw new NotSupportedException();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId account) => harness.Actor?.SyncNow();

        public void Retry(AccountId account) => harness.Actor?.Retry();

        public void SettingsChanged(AccountId account) => harness.Actor?.SettingsChanged();

        public void SystemResumed() => harness.Actor?.ConnectionsMayBeStale();
    }
}

/// <summary>以測試環境的同步執行者實作的遠端搜尋入口；沒有執行者時命令不送出，以無法連線結束（與經由監督者時相同）。</summary>
internal sealed class ActorRemoteSearchGateway(Func<IAccountSyncActor?> actor) : IRemoteSearchGateway
{
    public Task<RemoteFolderHits> SearchAsync(AccountId account, FolderId folder, SearchQuery query, CancellationToken cancellationToken) =>
        actor() is { } running
            ? running.SearchRemoteAsync(folder, query, cancellationToken)
            : Task.FromException<RemoteFolderHits>(NotSyncing());

    public Task<RemoteBringInResult> BringInAsync(AccountId account, FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
        actor() is { } running
            ? running.BringInRemoteHitsAsync(folder, uidValidity, uids, cancellationToken)
            : Task.FromException<RemoteBringInResult>(NotSyncing());

    private static MailErrorException NotSyncing() => new(new MailError(MailErrorReason.Unreachable, "REMOTE SEARCH no actor"));
}
