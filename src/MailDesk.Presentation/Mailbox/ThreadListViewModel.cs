using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Mailbox;

/// <summary>清單為什麼是空的；各有不同的說明文字。</summary>
public enum ThreadListEmptyKind
{
    /// <summary>還沒有任何帳號。</summary>
    NoAccounts,

    /// <summary>帳號正在做第一次完整的同步，郵件還在下載。</summary>
    InitialSync,

    /// <summary>帳號離線，看到的內容可能不完整。</summary>
    Offline,

    /// <summary>檢視中本來就沒有郵件。</summary>
    NoThreads,

    NoSearchResults,
    NoFilterResults,

    /// <summary>搜尋的查詢有無效的詞項，沒有執行；原因在 <see cref="ThreadListViewModel.SearchStatus"/>。</summary>
    InvalidSearch,

    /// <summary>搜尋的第一頁超過時間預算而停止，不代表沒有結果。</summary>
    IncompleteSearch,
}

/// <summary>
/// 討論串清單：訂閱目前檢視的即時查詢，以增量的方式套用變動，並把已載入的項目交給工作脈絡。
/// 每一列是否被選取、是否為前導項目都取自工作脈絡。
/// </summary>
/// <remarks>
/// 讀取介面的通知可能來自任何執行緒；這裡一律經由建構時指定的同步內容轉到介面執行緒再套用。
/// 其他成員都必須在介面執行緒上呼叫。
/// </remarks>
public sealed class ThreadListViewModel : ObservableObject, IDisposable
{
    /// <summary>搜尋結果每次載入的討論串數量，不論一般清單的數量。</summary>
    public const int SearchPageSize = 100;

    private readonly WorkspaceContext _workspace;
    private readonly IThreadListSource _source;
    private readonly IMailboxDirectory _directory;
    private readonly SyncStatusViewModel _status;
    private readonly TimeProvider _timeProvider;
    private readonly SynchronizationContext _uiContext;
    private readonly int _pageSize;
    private readonly Dictionary<ThreadId, ThreadRowViewModel> _rowsById = [];
    private readonly HashSet<ThreadId> _readHere = [];
    private readonly PendingSyncTracker _pendingSync;
    private Dictionary<AccountId, Account> _accounts = [];
    private Dictionary<FolderId, FolderRole> _folderRoles = [];
    private IThreadListQuery? _query;
    private CancellationTokenSource _loadCancellation = new();
    private bool _activated;
    private bool _accountsLoaded;
    private bool _isLoading;
    private bool _isLoadingMore;
    private bool _hasMore;
    private ThreadListEmptyKind? _emptyKind;
    private SearchListStatus? _searchStatus;
    private Task _currentLoad = Task.CompletedTask;

    /// <param name="workspace">工作脈絡。</param>
    /// <param name="source">討論串清單的讀取介面。</param>
    /// <param name="directory">帳號的讀取介面，用來顯示帳號標記與判斷是否沒有帳號。</param>
    /// <param name="status">帳號的同步狀態；初次同步與離線的空狀態依它決定。</param>
    /// <param name="timeProvider">時間來源；時間文字與日期群組以它的「現在」與時區為準。</param>
    /// <param name="uiContext">讀取介面的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="pageSize">每次載入的討論串數量。</param>
    public ThreadListViewModel(
        WorkspaceContext workspace,
        IThreadListSource source,
        IMailboxDirectory directory,
        SyncStatusViewModel status,
        TimeProvider timeProvider,
        SynchronizationContext uiContext,
        int pageSize = 50)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        _workspace = workspace;
        _source = source;
        _directory = directory;
        _status = status;
        _timeProvider = timeProvider;
        _uiContext = uiContext;
        _pageSize = pageSize;
        _pendingSync = new PendingSyncTracker(timeProvider, uiContext);
        _pendingSync.Elapsed += OnPendingSyncElapsed;
        _workspace.ViewChanged += OnViewChanged;
        _workspace.SelectionChanged += OnSelectionChanged;
        _directory.Changed += OnDirectoryChanged;
        _status.StatusChanged += OnSyncStatusChanged;
    }

    /// <summary>已載入的列，依清單順序排列。只以插入、移除、移動與列內更新改變，不整批重建。</summary>
    public ObservableCollection<ThreadRowViewModel> Rows { get; } = [];

    /// <summary>正在載入檢視的第一批項目。</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set => SetProperty(ref _isLoadingMore, value);
    }

    /// <summary>已載入的範圍之後還有討論串，可以載入更多。</summary>
    public bool HasMore
    {
        get => _hasMore;
        private set => SetProperty(ref _hasMore, value);
    }

    public bool HasAccounts => _accounts.Count > 0;

    /// <summary>清單是空的原因；不是空的或仍在載入時為 <see langword="null"/>。</summary>
    public ThreadListEmptyKind? EmptyKind
    {
        get => _emptyKind;
        private set
        {
            if (SetProperty(ref _emptyKind, value))
            {
                OnPropertyChanged(nameof(EmptyTitle));
                OnPropertyChanged(nameof(EmptyDescription));
            }
        }
    }

    public string? EmptyTitle => EmptyKind switch
    {
        ThreadListEmptyKind.NoAccounts => MailboxStrings.Table["EmptyNoAccountsTitle"],
        ThreadListEmptyKind.InitialSync => MailboxStrings.Table["EmptyInitialSyncTitle"],
        ThreadListEmptyKind.Offline => MailboxStrings.Table["EmptyOfflineTitle"],
        ThreadListEmptyKind.NoThreads => MailboxStrings.Table["EmptyNoThreadsTitle" + ViewSuffix()],
        ThreadListEmptyKind.NoSearchResults => MailboxStrings.Table.Format("EmptyNoSearchResultsTitle", _workspace.CurrentView.SearchText),
        ThreadListEmptyKind.NoFilterResults => MailboxStrings.Table["EmptyNoFilterResultsTitle"],
        ThreadListEmptyKind.InvalidSearch => SearchListStrings.Table["EmptyInvalidSearchTitle"],
        ThreadListEmptyKind.IncompleteSearch => SearchListStrings.Table["EmptyIncompleteSearchTitle"],
        _ => null,
    };

    public string? EmptyDescription => EmptyKind switch
    {
        ThreadListEmptyKind.NoAccounts => MailboxStrings.Table["EmptyNoAccountsDescription"],
        ThreadListEmptyKind.InitialSync => MailboxStrings.Table["EmptyInitialSyncDescription"],
        ThreadListEmptyKind.Offline => MailboxStrings.Table["EmptyOfflineDescription"],
        ThreadListEmptyKind.NoThreads => MailboxStrings.Table["EmptyNoThreadsDescription" + ViewSuffix()],
        ThreadListEmptyKind.NoSearchResults => SearchStatusViewModel.NoResultsDescription(SearchStatus) ?? MailboxStrings.Table["EmptyNoSearchResultsDescription"],
        ThreadListEmptyKind.NoFilterResults => MailboxStrings.Table["EmptyNoFilterResultsDescription"],
        ThreadListEmptyKind.InvalidSearch => SearchListStrings.Table["EmptyInvalidSearchDescription"],
        ThreadListEmptyKind.IncompleteSearch => SearchListStrings.Table["EmptyIncompleteSearchDescription"],
        _ => null,
    };

    /// <summary>
    /// 搜尋結果的檢視的狀態（修正、無效的原因、涵蓋範圍）；不是搜尋的檢視、或還沒有任何狀態時為 <see langword="null"/>。
    /// 只有目前世代的狀態會出現在這裡。
    /// </summary>
    public SearchListStatus? SearchStatus
    {
        get => _searchStatus;
        private set => SetProperty(ref _searchStatus, value);
    }

    /// <summary>
    /// 目前檢視的第一次載入，或清單自己開始的載入（已載入的列全被移除、而後面還有討論串時的下一批）；
    /// 供呼叫端等待或觀察失敗。換成另一個載入時引發屬性變更的通知。
    /// </summary>
    public Task CurrentLoad
    {
        get => _currentLoad;
        private set => SetProperty(ref _currentLoad, value);
    }

    /// <summary>目前搜尋的遠端搜尋可以單獨取消（查詢實作 <see cref="IServerSearchCancellation"/>）。</summary>
    public bool CanCancelServerSearch => _query is IServerSearchCancellation;

    /// <summary>
    /// 「繼續搜尋」：目前的搜尋因為超過時間預算而沒有完成時，不設預算地重新執行第一頁；其他時候不做任何事。
    /// </summary>
    public void ContinueSearch()
    {
        if (_query is not ISearchThreadListQuery search || SearchStatus?.State != SearchResultState.Incomplete || IsLoading)
        {
            return;
        }

        search.DisableTimeBudget();
        IsLoading = true;
        UpdateEmptyState();
        CurrentLoad = LoadFirstPageAsync(search, PageSizeFor(search.View), _loadCancellation.Token);
    }

    /// <summary>「再找 200 封」：在伺服器上為這個帳號再找下一段；不是搜尋或沒有更多時不做任何事。</summary>
    public void SearchServerForMore(AccountId account) => (_query as ISearchThreadListQuery)?.SearchServerForMore(account);

    /// <summary>取消目前搜尋尚未完成的遠端搜尋；查詢不支援時不做任何事。</summary>
    public void CancelServerSearch() => (_query as IServerSearchCancellation)?.CancelServerSearch();

    /// <summary>讀取帳號並載入目前的檢視；之後檢視改變時自動重新載入。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        CurrentLoad = ActivateCoreAsync(cancellationToken);
        return CurrentLoad;
    }

    /// <summary>把已載入的範圍向後延伸一頁；沒有更多項目或正在載入時不做任何事。</summary>
    public async Task LoadMoreAsync(CancellationToken cancellationToken)
    {
        if (_query is not { } query || IsLoading || IsLoadingMore || !HasMore)
        {
            return;
        }

        IsLoadingMore = true;
        UpdateEmptyState();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _loadCancellation.Token);
        try
        {
            ThreadListPage page = await query.LoadMoreAsync(PageSizeFor(query.View), linked.Token);
            if (IsCurrent(page.Generation))
            {
                Append(page.Items);
                HasMore = page.HasMore;
                _workspace.SetItems(ItemIds(), []);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 檢視已經切換，舊檢視的結果不再需要
        }
        finally
        {
            if (_query == query)
            {
                // 清單是空的時，下一批沒有任何項目或載入失敗之後才顯示空狀態
                IsLoadingMore = false;
                UpdateEmptyState();
            }
        }
    }

    /// <summary>以新的「現在」重新產生時間文字與日期群組；外殼在時間跨過分鐘或日期時呼叫。</summary>
    public void RefreshTimes()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        foreach (ThreadRowViewModel row in Rows)
        {
            row.Update(row.Summary, ContextFor(row.Summary, now));
        }
    }

    /// <summary>已載入的討論串摘要；不在已載入的範圍時為 <see langword="null"/>。</summary>
    public ThreadSummary? FindThread(ThreadId thread) => _rowsById.GetValueOrDefault(thread)?.Summary;

    /// <summary>
    /// 這些討論串被這個應用程式標為已讀。未讀篩選的檢視中它們留在清單原位、顯示為已讀，
    /// 直到離開這個檢視或改變篩選；否則閱讀中的討論串會因為自動標已讀而離開清單，選取跟著跳走。
    /// </summary>
    public void RetainAsRead(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (_workspace.CurrentView.Filter != ThreadFilter.Unread)
        {
            return;
        }

        foreach (ThreadId thread in threads)
        {
            _readHere.Add(thread);
        }
    }

    /// <summary>這些討論串被其他本機操作改變，離開檢視時不再留下它們。</summary>
    public void ReleaseRetained(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        foreach (ThreadId thread in threads)
        {
            _readHere.Remove(thread);
        }
    }

    public void Dispose()
    {
        _workspace.ViewChanged -= OnViewChanged;
        _workspace.SelectionChanged -= OnSelectionChanged;
        _directory.Changed -= OnDirectoryChanged;
        _status.StatusChanged -= OnSyncStatusChanged;
        _pendingSync.Elapsed -= OnPendingSyncElapsed;
        _pendingSync.Dispose();
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        CloseQuery();
    }

    private async Task ActivateCoreAsync(CancellationToken cancellationToken)
    {
        await LoadAccountsAsync(cancellationToken);
        _activated = true;
        await Reopen();
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        if (_activated)
        {
            CurrentLoad = Reopen();
        }
    }

    // 關閉舊檢視的查詢、清空列，開啟新檢視的查詢並開始載入第一批項目
    private Task Reopen()
    {
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        _loadCancellation = new CancellationTokenSource();
        CloseQuery();
        Rows.Clear();
        _rowsById.Clear();

        // 留在未讀篩選中的已讀討論串只留到離開這個檢視或改變篩選為止（兩者都換掉檢視描述）
        _readHere.Clear();

        IThreadListQuery query = _source.Open(_workspace.CurrentView);
        query.Changed += OnQueryChanged;
        if (query is ISearchThreadListQuery search)
        {
            search.StatusChanged += OnSearchStatusChanged;
        }

        _query = query;
        SearchStatus = (query as ISearchThreadListQuery)?.Status;
        HasMore = false;
        IsLoadingMore = false;
        IsLoading = true;
        UpdateEmptyState();

        // 回到先前的檢視時至少載入離開時的數量，還原的選取才不會因為尚未載入而被去掉
        int count = Math.Max(PageSizeFor(query.View), _workspace.RestoredLoadedCount);
        return LoadFirstPageAsync(query, count, _loadCancellation.Token);
    }

    private async Task LoadFirstPageAsync(IThreadListQuery query, int count, CancellationToken cancellationToken)
    {
        try
        {
            ThreadListPage page = await query.LoadMoreAsync(count, cancellationToken);
            if (IsCurrent(page.Generation))
            {
                Append(page.Items);
                HasMore = page.HasMore;
                _workspace.SetItems(ItemIds(), []);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 檢視已經切換，舊檢視的結果不再需要
        }
        finally
        {
            if (_query == query)
            {
                // 載入的結果送達之前搜尋的狀態已經是這次執行的狀態
                if (query is ISearchThreadListQuery search)
                {
                    SearchStatus = search.Status;
                }

                IsLoading = false;
                UpdateEmptyState();
            }
        }
    }

    private void OnQueryChanged(object? sender, ThreadListChange change) => _uiContext.Post(_ => Apply(change), null);

    private void OnSearchStatusChanged(object? sender, SearchListStatus status) => _uiContext.Post(_ => ApplySearchStatus(status), null);

    private void ApplySearchStatus(SearchListStatus status)
    {
        // 檢視描述改變之後才送達的舊狀態直接丟棄
        if (!IsCurrent(status.Generation))
        {
            return;
        }

        SearchStatus = status;
        UpdateEmptyState();
    }

    private void Apply(ThreadListChange change)
    {
        // 檢視描述改變之後才送達的舊結果直接丟棄
        if (!IsCurrent(change.Generation))
        {
            return;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        foreach (ThreadSummary summary in change.Updated)
        {
            if (_rowsById.TryGetValue(summary.Id, out ThreadRowViewModel? row))
            {
                row.Update(summary, ContextFor(summary, now));
            }
        }

        HashSet<ThreadId> order = [.. change.Order];
        for (int i = Rows.Count - 1; i >= 0; i--)
        {
            ThreadRowViewModel gone = Rows[i];
            if (order.Contains(gone.Id) || Retain(gone, now))
            {
                continue;
            }

            _rowsById.Remove(gone.Id);
            _readHere.Remove(gone.Id);
            Rows.RemoveAt(i);
        }

        Dictionary<ThreadId, ThreadSummary> added = change.Added.ToDictionary(summary => summary.Id);
        int index = 0;
        foreach (ThreadId id in change.Order)
        {
            // 留下的已讀討論串不在查詢的順序中；跳過它們佔住的位置，其餘的列才排在正確的地方
            while (index < Rows.Count && !order.Contains(Rows[index].Id))
            {
                index++;
            }

            if (_rowsById.TryGetValue(id, out ThreadRowViewModel? row))
            {
                if (Rows[index] != row)
                {
                    Rows.Move(Rows.IndexOf(row), index);
                }
            }
            else if (added.TryGetValue(id, out ThreadSummary? summary))
            {
                Rows.Insert(index, CreateRow(summary, now));
            }
            else
            {
                continue;
            }

            index++;
        }

        HasMore = change.HasMore;
        _pendingSync.Retain(_rowsById.Keys);
        _workspace.SetItems(ItemIds(), change.Removed);

        // 已載入的列全被移除、而後面還有討論串：這裡不是「沒有郵件」，接著載入下一批。
        // 清單變空時畫面不一定會捲動，不能只靠捲動到底部的載入
        if (Rows.Count == 0 && HasMore && !IsLoading && !IsLoadingMore)
        {
            CurrentLoad = LoadMoreAsync(CancellationToken.None);
        }

        UpdateEmptyState();
    }

    /// <summary>
    /// 本機標為已讀而被未讀篩選排除的討論串留在原位，並改為顯示已讀；其他討論串照常離開清單。
    /// </summary>
    private bool Retain(ThreadRowViewModel row, DateTimeOffset now)
    {
        if (!_readHere.Contains(row.Id))
        {
            return false;
        }

        if (row.Summary.IsUnread)
        {
            row.Update(row.Summary with { IsUnread = false }, ContextFor(row.Summary, now));
        }

        return true;
    }

    private void Append(IReadOnlyList<ThreadSummary> items)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        foreach (ThreadSummary summary in items)
        {
            if (!_rowsById.ContainsKey(summary.Id))
            {
                Rows.Add(CreateRow(summary, now));
            }
        }
    }

    private ThreadRowViewModel CreateRow(ThreadSummary summary, DateTimeOffset now)
    {
        var row = new ThreadRowViewModel(summary, ContextFor(summary, now))
        {
            IsSelected = _workspace.IsSelected(summary.Id),
            IsLead = _workspace.Lead == summary.Id,
        };
        _rowsById[summary.Id] = row;
        return row;
    }

    private ThreadRowContext ContextFor(ThreadSummary summary, DateTimeOffset now) => new(
        now,
        _timeProvider.LocalTimeZone,
        CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek,
        _accounts.GetValueOrDefault(summary.Account),
        ShowsAccount: _workspace.CurrentView.Account is null && _accounts.Count > 1,
        _pendingSync.IsVisible(summary.Id, summary.IsPendingSync),
        PendingSyncTextFor(summary.Account));

    private string PendingSyncTextFor(AccountId account) => ActivityText.PendingSync(_status.For(account).Message);

    /// <summary>延遲到期：重新判斷每一列的待同步標示，其餘內容不變。</summary>
    private void OnPendingSyncElapsed(object? sender, EventArgs e)
    {
        foreach (ThreadRowViewModel row in Rows)
        {
            row.SetPendingSync(
                _pendingSync.IsVisible(row.Id, row.Summary.IsPendingSync),
                PendingSyncTextFor(row.Summary.Account));
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        ThreadId? lead = _workspace.Lead;
        foreach (ThreadRowViewModel row in Rows)
        {
            row.IsSelected = _workspace.IsSelected(row.Id);
            row.IsLead = row.Id == lead;
        }
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => _ = LoadAccountsAsync(CancellationToken.None), null);

    private async Task LoadAccountsAsync(CancellationToken cancellationToken)
    {
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        _accounts = directory.Accounts.ToDictionary(entry => entry.Account.Id, entry => entry.Account);
        _folderRoles = directory.Accounts
            .SelectMany(entry => Flatten(entry.Folders))
            .ToDictionary(folder => folder.Id, folder => folder.Role);
        _accountsLoaded = true;
        OnPropertyChanged(nameof(HasAccounts));
        RefreshTimes();
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        MailboxView view = _workspace.CurrentView;
        EmptyKind = Rows.Count > 0 ? null
            : _accountsLoaded && !HasAccounts ? ThreadListEmptyKind.NoAccounts
            : IsLoading || IsLoadingMore || !_accountsLoaded ? null
            : view.IsSearch && SearchStatus?.State == SearchResultState.Invalid ? ThreadListEmptyKind.InvalidSearch
            : view.IsSearch && SearchStatus?.State == SearchResultState.Incomplete ? ThreadListEmptyKind.IncompleteSearch

            // 搜尋沒有結果時由說明區分涵蓋範圍（內文未下載、回補未完成、需要連線），不以初次同步或離線的空狀態取代
            : view.IsSearch ? ThreadListEmptyKind.NoSearchResults
            : _status.IsInitialSync(view.Account) ? ThreadListEmptyKind.InitialSync
            : _status.IsOffline(view.Account) ? ThreadListEmptyKind.Offline
            : view.Filter != ThreadFilter.All ? ThreadListEmptyKind.NoFilterResults
            : ThreadListEmptyKind.NoThreads;

        // 搜尋文字與檢視的角色不同時標題也不同，即使種類相同
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
    }

    /// <summary>
    /// 「這裡沒有郵件」依檢視的角色有各自的文案；沒有對應文案的角色（使用者自建的資料夾與標籤）沒有後綴，
    /// 使用一般的文案。
    /// </summary>
    private string ViewSuffix()
    {
        MailboxView view = _workspace.CurrentView;
        FolderRole role = view.Kind switch
        {
            MailboxViewKind.UnifiedInbox => FolderRole.Inbox,
            MailboxViewKind.Drafts => FolderRole.Drafts,
            MailboxViewKind.Sent => FolderRole.Sent,
            MailboxViewKind.Starred => FolderRole.General,
            MailboxViewKind.AllMail => FolderRole.General,
            _ => view.Folder is { } folder ? _folderRoles.GetValueOrDefault(folder) : FolderRole.General,
        };

        if (view.Kind == MailboxViewKind.Starred)
        {
            return "_Starred";
        }

        if (view.Kind == MailboxViewKind.Snoozed)
        {
            return "_Snoozed";
        }

        if (view.Kind == MailboxViewKind.Reminders)
        {
            return "_Reminders";
        }

        return role switch
        {
            FolderRole.Inbox => "_Inbox",
            FolderRole.Drafts => "_Drafts",
            FolderRole.Sent => "_Sent",
            FolderRole.Archive => "_Archive",
            FolderRole.Junk => "_Junk",
            FolderRole.Trash => "_Trash",
            _ => string.Empty,
        };
    }

    private void OnSyncStatusChanged(object? sender, EventArgs e)
    {
        // 待同步圖示的說明含帳號的狀態；只更新正在顯示圖示的列
        foreach (ThreadRowViewModel row in Rows.Where(row => row.IsPendingSync))
        {
            row.SetPendingSync(true, PendingSyncTextFor(row.Summary.Account));
        }

        UpdateEmptyState();
    }

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private bool IsCurrent(long generation) => _query is not null && _query.Generation == generation;

    private int PageSizeFor(MailboxView view) => view.IsSearch ? SearchPageSize : _pageSize;

    private List<ThreadId> ItemIds() => [.. Rows.Select(row => row.Id)];

    private void CloseQuery()
    {
        if (_query is not null)
        {
            _query.Changed -= OnQueryChanged;
            if (_query is ISearchThreadListQuery search)
            {
                search.StatusChanged -= OnSearchStatusChanged;
            }

            _query.Dispose();
            _query = null;
        }
    }
}
