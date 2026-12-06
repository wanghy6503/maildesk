using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>搜尋介面測試共用的帳號、資料夾與檢視。</summary>
internal static class SearchData
{
    public static readonly FolderId WorkInbox = new(11);
    public static readonly FolderId WorkProjects = new(12);
    public static readonly FolderId WorkTrash = new(13);
    public static readonly FolderId WorkJunk = new(14);
    public static readonly FolderId PersonalInbox = new(21);
    public static readonly FolderId PersonalTravel = new(22);

    public static readonly MailboxView WorkInboxView = new(MailboxViewKind.Folder, Mail.Work, WorkInbox);

    public static MailboxDirectory Directory() => new(
        [
            new AccountFolders(Mail.WorkAccount,
            [
                Folder(WorkInbox, "INBOX", FolderRole.Inbox),
                Folder(WorkProjects, "專案 2026", FolderRole.General),
                Folder(WorkTrash, "Trash", FolderRole.Trash),
                Folder(WorkJunk, "Junk", FolderRole.Junk),
            ]),
            new AccountFolders(Mail.PersonalAccount,
            [
                Folder(PersonalInbox, "INBOX", FolderRole.Inbox),
                Folder(PersonalTravel, "旅行", FolderRole.General, isLabel: true),
            ]),
        ],
        new Dictionary<MailboxViewKind, FolderCounts>());

    private static MailFolder Folder(FolderId id, string name, FolderRole role, bool isLabel = false) =>
        new(id, name, role, isLabel, default, []);
}

/// <summary>
/// 搜尋的檢視開啟由測試控制狀態的搜尋查詢，其他檢視開啟一般的查詢；兩者的資料都由 <see cref="Data"/> 決定。
/// </summary>
internal sealed class ScriptedSearchSource : IThreadListSource
{
    private long _generation;

    public Func<MailboxView, IReadOnlyList<ThreadSummary>> Data { get; set; } = _ => [];

    /// <summary>每次執行搜尋的第一頁時採用的狀態；預設是完成、涵蓋完整、沒有遠端搜尋。</summary>
    public Func<ScriptedSearchQuery, SearchListStatus>? Status { get; set; }

    /// <summary>不是 <see langword="null"/> 時，搜尋的第一頁要等它完成才傳回（模擬搜尋中）。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>開啟的搜尋查詢可以單獨取消遠端搜尋。</summary>
    public bool CancellableServerSearch { get; set; }

    /// <summary>搜尋的檢視也開啟一般的查詢，像沒有本機搜尋的範例資料那樣沒有任何搜尋狀態。</summary>
    public bool WithoutSearchStatus { get; set; }

    public List<IThreadListQuery> Opened { get; } = [];

    public ScriptedSearchQuery? LastSearch => Opened.OfType<ScriptedSearchQuery>().LastOrDefault();

    public IThreadListQuery Open(MailboxView view)
    {
        long generation = ++_generation;
        IThreadListQuery query = !view.IsSearch || WithoutSearchStatus ? new PlainQuery(this, view, generation)
            : CancellableServerSearch ? new CancellableSearchQuery(this, view, generation)
            : new ScriptedSearchQuery(this, view, generation);
        Opened.Add(query);
        return query;
    }

    public static SearchCoverage Complete(int messages = 10) => new(messages, messages, [], default);

    private sealed class PlainQuery(ScriptedSearchSource source, MailboxView view, long generation) : IThreadListQuery
    {
        public event EventHandler<ThreadListChange>? Changed
        {
            add { }
            remove { }
        }

        public MailboxView View { get; } = view;

        public long Generation { get; } = generation;

        public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ThreadListPage(Generation, [.. source.Data(View).Take(count)], false));

        public void Dispose()
        {
        }
    }

}

internal sealed class CancellableSearchQuery(ScriptedSearchSource source, MailboxView view, long generation)
    : ScriptedSearchQuery(source, view, generation), IServerSearchCancellation
{
    public int CancelCalls { get; private set; }

    public void CancelServerSearch() => CancelCalls++;
}

internal class ScriptedSearchQuery(ScriptedSearchSource source, MailboxView view, long generation) : ISearchThreadListQuery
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

    public int Loads { get; private set; }

    public bool TimeBudgetDisabled { get; private set; }

    public List<AccountId> MoreRequests { get; } = [];

    public bool IsDisposed { get; private set; }

    public async ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
    {
        Loads++;
        if (source.Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        _status = source.Status?.Invoke(this)
            ?? new SearchListStatus(Generation, SearchResultState.Completed, SearchQueryParser.Parse(View.SearchText), ScriptedSearchSource.Complete());
        IReadOnlyList<ThreadSummary> items = _status.State == SearchResultState.Completed ? source.Data(View) : [];
        return new ThreadListPage(Generation, [.. items.Take(count)], false);
    }

    /// <summary>像重新查詢那樣發布一個新的狀態（例如遠端搜尋的進度）。</summary>
    public void Publish(SearchListStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(this, status);
    }

    public void DisableTimeBudget() => TimeBudgetDisabled = true;

    public void SearchServerForMore(AccountId account) => MoreRequests.Add(account);

    public void Dispose() => IsDisposed = true;
}

/// <summary>由測試決定內容與完成時機的收件者歷史。</summary>
internal sealed class FakeRecipients : IRecipientSuggestions
{
    private readonly Dictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);

    public List<RecipientSuggestion> All { get; } =
    [
        new("ming@example.com", "王小明", 30, DateTimeOffset.UnixEpoch),
        new("mei@example.org", "林美", 20, DateTimeOffset.UnixEpoch),
        new("boss@example.net", null, 10, DateTimeOffset.UnixEpoch),
    ];

    public List<(IReadOnlyList<AccountId> Accounts, string Query)> Calls { get; } = [];

    /// <summary>查詢這些文字時要等測試呼叫 <see cref="Release"/> 才傳回。</summary>
    public HashSet<string> Held { get; } = new(StringComparer.Ordinal);

    public List<CancellationToken> Tokens { get; } = [];

    public async Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default)
    {
        Calls.Add((accounts, query));
        Tokens.Add(cancellationToken);
        if (Held.Contains(query))
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _gates[query] = gate;
            await gate.Task;
        }

        return [.. All.Where(r => RecipientMatching.Matches(r.DisplayName, r.Address, query)).Take(limit)];
    }

    public void Release(string query) => _gates[query].SetResult();
}

internal sealed class FakeRecentSearches(TimeProvider time) : IRecentSearchStore
{
    public List<RecentSearch> Items { get; } = [];

    public Task<IReadOnlyList<RecentSearch>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RecentSearch>>([.. Items.OrderByDescending(r => r.LastUsedAt).Take(IRecentSearchStore.Capacity)]);

    public Task RecordAsync(string queryText, MailboxView scope, CancellationToken cancellationToken = default)
    {
        MailboxView stored = scope with { SearchText = string.Empty };
        Items.RemoveAll(r => r.QueryText == queryText && r.Scope == stored);
        Items.Add(new RecentSearch(queryText, stored, time.GetUtcNow().AddTicks(Items.Count)));
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Items.Clear();
        return Task.CompletedTask;
    }
}

internal sealed class FakeSavedSearches : ISavedSearchStore
{
    private long _next;

    public event EventHandler? Changed;

    public List<SavedSearch> Items { get; } = [];

    public Task<IReadOnlyList<SavedSearch>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SavedSearch>>([.. Items]);

    public Task<SavedSearch> CreateAsync(string name, string queryText, MailboxView scope, CancellationToken cancellationToken = default)
    {
        var search = new SavedSearch(new SavedSearchId(++_next), name.Trim(), queryText.Trim(), scope with { SearchText = string.Empty });
        Items.Add(search);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(search);
    }

    public Task<bool> RenameAsync(SavedSearchId id, string name, CancellationToken cancellationToken = default) =>
        Update(id, s => s with { Name = name.Trim() });

    public Task<bool> ChangeScopeAsync(SavedSearchId id, MailboxView scope, CancellationToken cancellationToken = default) =>
        Update(id, s => s with { Scope = scope with { SearchText = string.Empty } });

    public Task<bool> DeleteAsync(SavedSearchId id, CancellationToken cancellationToken = default)
    {
        bool removed = Items.RemoveAll(s => s.Id == id) > 0;
        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return Task.FromResult(removed);
    }

    public Task<bool> MoveAsync(SavedSearchId id, int index, CancellationToken cancellationToken = default)
    {
        SavedSearch? search = Items.Find(s => s.Id == id);
        if (search is null)
        {
            return Task.FromResult(false);
        }

        Items.Remove(search);
        Items.Insert(Math.Clamp(index, 0, Items.Count), search);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }

    private Task<bool> Update(SavedSearchId id, Func<SavedSearch, SavedSearch> change)
    {
        int index = Items.FindIndex(s => s.Id == id);
        if (index < 0)
        {
            return Task.FromResult(false);
        }

        Items[index] = change(Items[index]);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }
}

/// <summary>以替身組成的搜尋介面：工作脈絡、清單、搜尋欄、說明列與已儲存的搜尋。通知立即在呼叫的執行緒上送達。</summary>
internal sealed class SearchHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public SearchHarness(MailboxView? start = null, bool withStores = true)
    {
        Workspace = new WorkspaceContext(start ?? SearchData.WorkInboxView);
        Directory.Value = SearchData.Directory();
        Time = new FixedTimeProvider(FixedTimeProvider.Thursday);
        Recents = withStores ? new FakeRecentSearches(Time) : null;
        Saved = withStores ? new FakeSavedSearches() : null;
        Engine = new SearchSuggestionEngine(Recipients, Recents, Time);
        var ui = new InlineSynchronizationContext();
        List = new ThreadListViewModel(Workspace, Source, Directory, Mail.NoSync(), Time, ui);
        Bar = new SearchBarViewModel(Workspace, Directory, List, Engine, Recents, ui, Failures.Add);
        Status = new SearchStatusViewModel(Workspace, List, Bar);
        Toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        Confirmations = new ConfirmationService(ConfirmationPresenter);
        SavedSearches = new SavedSearchesViewModel(Workspace, Bar, Saved, Confirmations, Toasts, Overlays, ui, Failures.Add);
    }

    public WorkspaceContext Workspace { get; }

    public FakeDirectory Directory { get; } = new();

    public ScriptedSearchSource Source { get; } = new();

    public FixedTimeProvider Time { get; }

    public FakeRecipients Recipients { get; } = new();

    public FakeRecentSearches? Recents { get; }

    public FakeSavedSearches? Saved { get; }

    public SearchSuggestionEngine Engine { get; }

    public ThreadListViewModel List { get; }

    public SearchBarViewModel Bar { get; }

    public SearchStatusViewModel Status { get; }

    public ToastService Toasts { get; }

    public RecordingConfirmationPresenter ConfirmationPresenter { get; } = new();

    public ConfirmationService Confirmations { get; }

    public RecordingPresenter Overlays { get; } = new();

    public SavedSearchesViewModel SavedSearches { get; }

    public List<Exception> Failures { get; } = [];

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<SearchHarness> StartAsync()
    {
        await List.ActivateAsync(Token);
        await Bar.ActivateAsync(Token);
        await SavedSearches.ActivateAsync(Token);
        return this;
    }

    /// <summary>像使用者那樣在搜尋欄輸入文字並按 Enter，等待清單載入完成。</summary>
    public async Task SubmitAsync(string text)
    {
        Bar.Text = text;
        Bar.Submit();
        await List.CurrentLoad;
    }

    public void Dispose()
    {
        SavedSearches.Dispose();
        Status.Dispose();
        Bar.Dispose();
        List.Dispose();
        _culture.Dispose();
    }
}
