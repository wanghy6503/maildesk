using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Mailbox;

/// <summary>搜尋結果的空狀態區分查詢無效、沒有完成與沒有結果；搜尋的狀態只採用目前世代的。</summary>
public sealed class SearchEmptyStateTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeSearchSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakeMailSyncService _sync = new();
    private readonly SyncStatusViewModel _status;

    public SearchEmptyStateTests() => _status = Mail.Sync(_sync);

    public void Dispose()
    {
        _status.Dispose();
        _culture.Dispose();
    }

    [Theory]
    [InlineData(SearchResultState.Invalid, ThreadListEmptyKind.InvalidSearch, "查詢無效")]
    [InlineData(SearchResultState.Incomplete, ThreadListEmptyKind.IncompleteSearch, "搜尋沒有完成")]
    [InlineData(SearchResultState.Completed, ThreadListEmptyKind.NoSearchResults, "找不到符合「季報」的郵件")]
    public async Task An_empty_search_explains_whether_the_query_was_invalid_incomplete_or_found_nothing(SearchResultState state, ThreadListEmptyKind kind, string title)
    {
        _source.State = state;
        using ThreadListViewModel list = await ActivatedAsync();

        _workspace.Search("季報");
        await list.CurrentLoad;

        Assert.Equal(kind, list.EmptyKind);
        Assert.StartsWith(title, list.EmptyTitle, StringComparison.Ordinal);
        Assert.NotNull(list.EmptyDescription);
        Assert.Equal(state, list.SearchStatus!.State);
    }

    [Fact]
    public async Task A_later_status_of_the_current_search_updates_the_empty_state_and_an_older_one_is_ignored()
    {
        _source.State = SearchResultState.Invalid;
        using ThreadListViewModel list = await ActivatedAsync();
        _workspace.Search("in:later");
        await list.CurrentLoad;
        FakeSearchQuery first = _source.Last!;

        _workspace.Search("in:later 報價");
        await list.CurrentLoad;
        FakeSearchQuery second = _source.Last!;

        first.Publish(SearchResultState.Completed);
        Assert.Equal(ThreadListEmptyKind.InvalidSearch, list.EmptyKind);

        second.Publish(SearchResultState.Completed);
        Assert.Equal(ThreadListEmptyKind.NoSearchResults, list.EmptyKind);
        Assert.Equal(second.Generation, list.SearchStatus!.Generation);
    }

    [Fact]
    public async Task Search_results_are_loaded_a_hundred_threads_at_a_time()
    {
        using ThreadListViewModel list = await ActivatedAsync();

        _workspace.Search("季報");
        await list.CurrentLoad;

        Assert.Equal([ThreadListViewModel.SearchPageSize], _source.Last!.Requests);
        Assert.Equal(100, ThreadListViewModel.SearchPageSize);
    }

    [Fact]
    public async Task Leaving_the_search_clears_the_search_status()
    {
        using ThreadListViewModel list = await ActivatedAsync();
        _workspace.Search("季報");
        await list.CurrentLoad;
        Assert.NotNull(list.SearchStatus);

        _workspace.Search(string.Empty);
        await list.CurrentLoad;

        Assert.Null(list.SearchStatus);
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
    }

    private async Task<ThreadListViewModel> ActivatedAsync()
    {
        var list = new ThreadListViewModel(_workspace, _source, _directory, _status, _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return list;
    }

    /// <summary>搜尋的檢視開啟替身的搜尋查詢（沒有任何結果、狀態由測試決定），其他檢視開啟沒有結果的一般查詢。</summary>
    private sealed class FakeSearchSource : IThreadListSource
    {
        private long _generation;

        public SearchResultState State { get; set; } = SearchResultState.Completed;

        public FakeSearchQuery? Last { get; private set; }

        public IThreadListQuery Open(MailboxView view)
        {
            long generation = ++_generation;
            if (!view.IsSearch)
            {
                return new PlainQuery(view, generation);
            }

            Last = new FakeSearchQuery(view, generation, State);
            return Last;
        }
    }

    private sealed class PlainQuery(MailboxView view, long generation) : IThreadListQuery
    {
        public event EventHandler<ThreadListChange>? Changed
        {
            add { }
            remove { }
        }

        public MailboxView View { get; } = view;

        public long Generation { get; } = generation;

        public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ThreadListPage(Generation, [], false));

        public void Dispose()
        {
        }
    }

    private sealed class FakeSearchQuery(MailboxView view, long generation, SearchResultState? state) : ISearchThreadListQuery
    {
        private SearchListStatus _status = new(generation, SearchResultState.Searching, null, null);

        public event EventHandler<ThreadListChange>? Changed
        {
            add { }
            remove { }
        }

        public event EventHandler<SearchListStatus>? StatusChanged;

        public MailboxView View { get; } = view;

        public long Generation { get; } = generation;

        public SearchListStatus Status => _status;

        public List<int> Requests { get; } = [];

        public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
        {
            Requests.Add(count);
            if (state is { } final)
            {
                _status = new SearchListStatus(Generation, final, SearchQueryParser.Parse(View.SearchText), null);
            }

            return ValueTask.FromResult(new ThreadListPage(Generation, [], false));
        }

        public void Publish(SearchResultState next)
        {
            _status = _status with { State = next };
            StatusChanged?.Invoke(this, _status);
        }

        public void DisableTimeBudget()
        {
        }

        public void Dispose()
        {
        }
    }
}
