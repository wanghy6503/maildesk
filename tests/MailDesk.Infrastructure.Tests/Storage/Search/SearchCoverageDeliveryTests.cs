using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 涵蓋範圍送達的時機：結果不等涵蓋範圍的計數（另一個讀取，算好之後以狀態通知），重新查詢在新的算好之前保留上一次的；
/// 同一個範圍與結構化條件的計數在沒有變更時由之後的搜尋沿用，有變更之後重新計算。
/// </summary>
public sealed class SearchCoverageDeliveryTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_first_page_does_not_wait_for_the_coverage_which_follows_as_a_status_change()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        long thread = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Body = "內文", Minute = 1 })).Thread.Value;
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("其他") { Minute = 2 });
        var reader = new GateReader(_fixture.Storage) { HoldFrom = 2 };
        using var query = (ISearchThreadListQuery)Source(reader).Open(LocalSearchFixture.Everywhere("報價"));
        Task<SearchListStatus> covered = NextCoverageAsync(query);

        ThreadListPage page = await query.LoadMoreAsync(100, LocalSearchFixture.Token);

        Assert.Equal([thread], page.Items.Select(i => i.Id.Value));
        Assert.Equal(SearchResultState.Completed, query.Status.State);
        Assert.Null(query.Status.Coverage);
        Assert.False(covered.IsCompleted);

        reader.Release();
        SearchListStatus status = await covered.WaitAsync(TimeSpan.FromSeconds(30), LocalSearchFixture.Token);
        Assert.Equal((2, 1), (status.Coverage!.MessageCount, status.Coverage.IndexedBodyCount));
        Assert.Equal(SearchResultState.Completed, status.State);
        Assert.Equal(query.Generation, status.Generation);
        Assert.Equal(status, query.Status);
    }

    [Fact]
    public async Task The_counts_are_reused_for_other_text_in_the_same_scope_until_something_changes()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Body = "內文", Minute = 1 });
        var reader = new GateReader(_fixture.Storage);
        ThreadListSource source = Source(reader);

        SearchCoverage first = await CoverageAsync(source, "報價");
        int reads = reader.Reads;
        SearchCoverage again = await CoverageAsync(source, "會議 OR 內文");

        // 只讀了結果：計數取自快取
        Assert.Equal(reads + 1, reader.Reads);
        Assert.Equal(first, again);

        // 不同的結構化條件是另一份計數
        Assert.Equal(0, (await CoverageAsync(source, "is:unread 報價")).MessageCount);
        Assert.Equal(reads + 3, reader.Reads);

        await _fixture.DeliverAsync(a, inbox, new SearchMessage("新信") { Minute = 2 });
        reads = reader.Reads;
        SearchCoverage changed = await CoverageAsync(source, "報價");

        Assert.Equal(reads + 2, reader.Reads);
        Assert.Equal(2, changed.MessageCount);
    }

    [Fact]
    public async Task A_re_query_keeps_the_previous_coverage_until_the_new_one_is_ready()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 });
        var reader = new GateReader(_fixture.Storage);
        using var query = (ISearchThreadListQuery)Source(reader).Open(LocalSearchFixture.Everywhere("報價"));
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);
        await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        Assert.Equal(1, query.Status.Coverage!.MessageCount);

        // 重新查詢的讀取照常，之後涵蓋範圍的讀取等待
        reader.HoldFrom = reader.Reads + 2;
        Task<SearchListStatus> covered = NextCoverageAsync(query, s => s.Coverage!.MessageCount == 2);
        long added = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 新") { Minute = 2 })).Thread.Value;
        _fixture.Settle();

        Assert.Equal([added], Assert.Single(changes).Added.Select(i => i.Id.Value));
        Assert.Equal(1, query.Status.Coverage!.MessageCount);

        reader.Release();
        SearchListStatus status = await covered.WaitAsync(TimeSpan.FromSeconds(30), LocalSearchFixture.Token);
        Assert.Equal(2, status.Coverage!.MessageCount);
        Assert.Equal(SearchResultState.Completed, status.State);
    }

    private ThreadListSource Source(IStorageReader reader) =>
        new(reader, _fixture.Storage, _fixture.Time, NullLogger<ThreadListSource>.Instance, _fixture.Normalizer, _fixture.IndexStatus)
        {
            SearchTimeBudget = TimeSpan.FromSeconds(3),
        };

    /// <summary>開啟、載入第一頁並等到涵蓋範圍送達，傳回它。</summary>
    private static async Task<SearchCoverage> CoverageAsync(ThreadListSource source, string text)
    {
        using var query = (ISearchThreadListQuery)source.Open(LocalSearchFixture.Everywhere(text));
        Task<SearchListStatus> covered = NextCoverageAsync(query);
        await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        return query.Status.Coverage ?? (await covered.WaitAsync(TimeSpan.FromSeconds(30), LocalSearchFixture.Token)).Coverage!;
    }

    /// <summary>下一個有涵蓋範圍（而且符合 <paramref name="match"/>）的狀態通知。</summary>
    private static Task<SearchListStatus> NextCoverageAsync(ISearchThreadListQuery query, Func<SearchListStatus, bool>? match = null)
    {
        var next = new TaskCompletionSource<SearchListStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        query.StatusChanged += (_, status) =>
        {
            if (status.Coverage is not null && (match is null || match(status)))
            {
                next.TrySetResult(status);
            }
        };
        return next.Task;
    }

    /// <summary>讀取端的包裝：第 <see cref="HoldFrom"/> 次（從 1 起算）以後的讀取等到 <see cref="Release"/> 才執行。</summary>
    private sealed class GateReader(IStorageReader inner) : IStorageReader
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;

        public int HoldFrom { get; set; } = int.MaxValue;

        public int Reads => Volatile.Read(ref _reads);

        public void Release() => _released.TrySetResult();

        public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _reads) < HoldFrom ? inner.ReadAsync(query, cancellationToken) : HeldAsync(query, cancellationToken);

        private async Task<T> HeldAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken)
        {
            await _released.Task.WaitAsync(cancellationToken);
            return await inner.ReadAsync(query, cancellationToken);
        }
    }
}
