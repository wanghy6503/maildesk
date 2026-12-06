using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Search;

/// <summary>說明列上一行的種類，供外觀層選擇圖示與樣式。</summary>
public enum SearchStatusLineKind
{
    /// <summary>正在搜尋這台電腦上的郵件。</summary>
    Searching,

    /// <summary>涵蓋範圍：搜尋了多少封郵件的標頭與內文。</summary>
    Coverage,

    /// <summary>較舊的郵件尚未同步。</summary>
    Backfill,

    /// <summary>索引更新中。</summary>
    Indexing,

    /// <summary>不含只在垃圾桶或垃圾郵件中的郵件。</summary>
    ExcludesTrash,

    /// <summary>無效的詞項與原因。</summary>
    Invalid,

    /// <summary>解析器做的修正。</summary>
    Corrected,

    /// <summary>遠端搜尋的狀態。</summary>
    Remote,

    /// <summary>搜尋欄中還沒執行的查詢的說明（例如以描述搜尋轉換的條件）。</summary>
    Pending,
}

/// <summary>說明列或空狀態上的一個動作。</summary>
/// <param name="Id">穩定的識別碼（自動化識別碼）。</param>
/// <param name="Label">按鈕的文字。</param>
/// <param name="Execute">執行。</param>
public sealed record SearchStatusAction(string Id, string Label, Action Execute);

/// <summary>說明列上的一行：文字與可選的動作。</summary>
public sealed record SearchStatusLine(SearchStatusLineKind Kind, string Text, SearchStatusAction? Action = null);

/// <summary>
/// 搜尋結果上方的說明列與沒有結果時的動作：搜尋中、涵蓋範圍、回補未完成、索引更新中、遠端搜尋的狀態、
/// 查詢無效與查詢已修正，沒有結果與搜尋沒有完成時的空狀態動作，以及「也搜尋垃圾桶與垃圾郵件」「清除條件」「繼續搜尋」「再找 200 封」「取消」。
/// 只採用清單目前世代的搜尋狀態，切換範圍或查詢之後舊的狀態不會出現。
/// </summary>
/// <remarks>所有成員都必須在介面執行緒上呼叫。</remarks>
public sealed class SearchStatusViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly ThreadListViewModel _list;
    private readonly SearchBarViewModel _bar;
    private IReadOnlyList<SearchStatusLine> _lines = [];
    private IReadOnlyList<SearchStatusAction> _emptyActions = [];

    /// <param name="workspace">工作脈絡：目前的檢視與搜尋的更換、離開。</param>
    /// <param name="list">清單：目前世代的搜尋狀態、是否正在載入與搜尋的動作。</param>
    /// <param name="bar">搜尋欄：修正、條件與帳號的名稱。</param>
    public SearchStatusViewModel(WorkspaceContext workspace, ThreadListViewModel list, SearchBarViewModel bar)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(bar);
        _workspace = workspace;
        _list = list;
        _bar = bar;
        _workspace.ViewChanged += OnChanged;
        _list.PropertyChanged += OnListChanged;
        _bar.PropertyChanged += OnBarChanged;
        Update();
    }

    /// <summary>
    /// 說明列的各行，依顯示順序。搜尋欄有還沒執行的查詢時，第一行是它的說明與「取消」（捨棄它）；
    /// 除此之外，不是搜尋結果時是空的。
    /// </summary>
    public IReadOnlyList<SearchStatusLine> Lines
    {
        get => _lines;
        private set
        {
            if (SetProperty(ref _lines, value))
            {
                OnPropertyChanged(nameof(IsVisible));
            }
        }
    }

    /// <summary>說明列有內容。</summary>
    public bool IsVisible => Lines.Count > 0;

    /// <summary>清單空白時的動作（最多兩個）：沒有結果時「也搜尋垃圾桶與垃圾郵件」與「清除條件」，沒有完成時「繼續搜尋」。</summary>
    public IReadOnlyList<SearchStatusAction> EmptyActions
    {
        get => _emptyActions;
        private set => SetProperty(ref _emptyActions, value);
    }

    /// <summary>
    /// 搜尋沒有結果時空狀態的說明，依涵蓋範圍：部分內文未下載（遠端搜尋自動進行，離線時說明需要連線）、回補未完成、
    /// 索引更新中；涵蓋完整或還沒有涵蓋範圍時為 <see langword="null"/>，使用一般的說明。
    /// </summary>
    public static string? NoResultsDescription(SearchListStatus? status)
    {
        if (status is not { State: SearchResultState.Completed, Coverage: { } coverage })
        {
            return null;
        }

        int missing = coverage.MessageCount - coverage.IndexedBodyCount;
        if (missing > 0)
        {
            string text = SearchStrings.Table.Format("Empty.BodiesMissing", missing.ToString("N0", CultureInfo.CurrentCulture));
            string? remote = status.Remote.Any(r => r.State == RemoteSearchState.Searching) ? SearchStrings.Table["Empty.RemoteRunning"]
                : status.Remote.Any(r => r.Reason == RemoteSearchReason.NeedsConnection) ? SearchStrings.Table["Empty.NeedsConnection"]
                : null;
            return remote is null ? text : SearchStrings.Table.Format("Empty.Join", text, remote);
        }

        if (coverage.AccountsWithIncompleteBackfill.Count > 0)
        {
            return SearchStrings.Table["Empty.Backfill"];
        }

        return coverage.IndexProgress.IsBackfilling ? SearchStrings.Table["Empty.Indexing"] : null;
    }

    public void Dispose()
    {
        _workspace.ViewChanged -= OnChanged;
        _list.PropertyChanged -= OnListChanged;
        _bar.PropertyChanged -= OnBarChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Update();

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ThreadListViewModel.SearchStatus) or nameof(ThreadListViewModel.IsLoading) or nameof(ThreadListViewModel.EmptyKind))
        {
            Update();
        }
    }

    private void OnBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SearchBarViewModel.Corrections) or nameof(SearchBarViewModel.ConditionChips) or nameof(SearchBarViewModel.ScopeChips)
            or nameof(SearchBarViewModel.PendingNote))
        {
            Update();
        }
    }

    private void Update()
    {
        MailboxView view = _workspace.CurrentView;
        SearchStatusLine? pending = _bar.PendingNote is { } note
            ? new SearchStatusLine(SearchStatusLineKind.Pending, note, Action("search.discardPending", "Status.Cancel", _bar.DiscardPending))
            : null;
        if (!view.IsSearch)
        {
            Lines = pending is null ? [] : [pending];
            EmptyActions = [];
            return;
        }

        List<SearchStatusLine> lines = pending is null ? [] : [pending];
        SearchListStatus? status = _list.SearchStatus;
        if (_list.IsLoading)
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Searching, SearchStrings.Table["Status.Searching"], Action("search.cancel", "Status.Cancel", () => _workspace.Search(string.Empty))));
        }

        foreach (SearchTermError error in status?.State == SearchResultState.Invalid ? status.Parse?.Errors ?? [] : [])
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Invalid, SearchStrings.Table.Format("Status.Invalid", error.Term.ToQueryText(), SearchLabels.Reason(error.Reason))));
        }

        IEnumerable<SearchCorrection> corrections = _bar.Corrections.Concat(status?.Parse?.Corrections ?? []).DistinctBy(c => (c.Kind, c.Text));
        foreach (SearchCorrection correction in corrections)
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Corrected, SearchStrings.Table.Format("Status.Corrected", SearchLabels.Correction(correction))));
        }

        if (!_list.IsLoading && status is { State: SearchResultState.Completed, Coverage: { } coverage })
        {
            AddCoverage(lines, view, coverage);
            AddRemote(lines, status.Remote);
        }

        Lines = lines;
        EmptyActions = _list.EmptyKind switch
        {
            ThreadListEmptyKind.NoSearchResults => NoResultsActions(view),
            ThreadListEmptyKind.IncompleteSearch => [ContinueAction()],
            _ => [],
        };
    }

    private void AddCoverage(List<SearchStatusLine> lines, MailboxView view, SearchCoverage coverage)
    {
        lines.Add(new SearchStatusLine(
            SearchStatusLineKind.Coverage,
            SearchStrings.Table.Format("Status.Coverage", coverage.MessageCount.ToString("N0", CultureInfo.CurrentCulture), coverage.IndexedBodyCount.ToString("N0", CultureInfo.CurrentCulture))));

        if (coverage.AccountsWithIncompleteBackfill.Count > 0)
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Backfill, SearchStrings.Table.Format("Status.Backfill", Accounts(coverage.AccountsWithIncompleteBackfill))));
        }

        if (coverage.IndexProgress is { IsBackfilling: true } progress)
        {
            int percent = progress.Total <= 0 ? 0 : (int)Math.Clamp((progress.Total - progress.Pending) * 100L / progress.Total, 0, 100);
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Indexing, SearchStrings.Table.Format("Status.Indexing", percent)));
        }

        if (CanIncludeTrash(view))
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.ExcludesTrash, SearchStrings.Table["Status.ExcludesTrash"], IncludeTrashAction(view)));
        }
    }

    private void AddRemote(List<SearchStatusLine> lines, IReadOnlyList<RemoteSearchStatus> remote)
    {
        List<RemoteSearchStatus> searching = [.. remote.Where(r => r.State == RemoteSearchState.Searching)];
        if (searching.Count > 0)
        {
            SearchStatusAction? cancel = _list.CanCancelServerSearch ? Action("search.cancelServer", "Status.Cancel", _list.CancelServerSearch) : null;
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Remote, SearchStrings.Table.Format("Remote.Searching", Accounts([.. searching.Select(r => r.Account)])), cancel));
        }

        if (remote.Any(r => r.Reason == RemoteSearchReason.LocalConditionsOnly))
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Remote, SearchStrings.Table["Remote.LocalOnly"]));
        }

        foreach (RemoteSearchStatus account in remote)
        {
            string name = SearchScopes.AccountName(account.Account, _bar.Directory);
            if (account.State == RemoteSearchState.Completed)
            {
                lines.Add(new SearchStatusLine(SearchStatusLineKind.Remote, SearchStrings.Table.Format("Remote.Fetched", name, account.Fetched.ToString("N0", CultureInfo.CurrentCulture))));
            }

            if (account.HasMore && account.State != RemoteSearchState.Searching)
            {
                AccountId id = account.Account;
                lines.Add(new SearchStatusLine(
                    SearchStatusLineKind.Remote,
                    SearchStrings.Table.Format("Remote.HasMore", name),
                    new SearchStatusAction("search.more." + id.Value.ToString(CultureInfo.InvariantCulture), SearchStrings.Table["Remote.More"], () => _list.SearchServerForMore(id))));
            }

            string? reason = account.State == RemoteSearchState.Searching ? null : account.Reason switch
            {
                RemoteSearchReason.NeedsConnection => "Remote.NeedsConnection",
                RemoteSearchReason.NotSyncing => "Remote.NotSyncing",
                RemoteSearchReason.NotSupported => "Remote.NotSupported",
                RemoteSearchReason.Failed => "Remote.Failed",
                _ => null,
            };
            if (reason is not null)
            {
                lines.Add(new SearchStatusLine(SearchStatusLineKind.Remote, SearchStrings.Table.Format(reason, name)));
            }
        }

        // 遠端與本機比對方式的差異只說明一次
        if (remote.Any(r => r.State is RemoteSearchState.Searching or RemoteSearchState.Completed))
        {
            lines.Add(new SearchStatusLine(SearchStatusLineKind.Remote, SearchStrings.Table["Remote.Semantics"]));
        }
    }

    private List<SearchStatusAction> NoResultsActions(MailboxView view)
    {
        List<SearchStatusAction> actions = [];
        if (CanIncludeTrash(view))
        {
            actions.Add(IncludeTrashAction(view));
        }

        if (_bar.ConditionChips.Any(chip => chip.Kind is SearchChipKind.Condition or SearchChipKind.Filter))
        {
            actions.Add(Action("search.clearConditions", "Empty.ClearConditions", ClearConditions));
        }

        return actions;
    }

    /// <summary>清除條件：去掉篩選與條件 chip，保留文字；沒有剩下任何詞項時離開搜尋結果。</summary>
    private void ClearConditions()
    {
        MailboxView view = _workspace.CurrentView;
        string text = SearchBarViewModel.Split(SearchQueryParser.Parse(view.SearchText).Query).Text;
        if (text.Length == 0)
        {
            _workspace.Search(string.Empty);
            return;
        }

        _workspace.Search(view with { Filter = ThreadFilter.All, SearchText = text });
    }

    private bool CanIncludeTrash(MailboxView view) => !view.SearchIncludesTrashAndSpam && !SearchScopes.IsTrashOrSpam(view, _bar.Directory);

    private SearchStatusAction IncludeTrashAction(MailboxView view) =>
        Action("search.includeTrashAndSpam", "Status.IncludeTrash", () => _workspace.Search(view with { SearchIncludesTrashAndSpam = true }));

    private SearchStatusAction ContinueAction() => Action("search.continue", "Status.Continue", _list.ContinueSearch);

    private string Accounts(IReadOnlyList<AccountId> accounts) =>
        string.Join(SearchStrings.Table["List.Separator"], accounts.Select(account => SearchScopes.AccountName(account, _bar.Directory)));

    private static SearchStatusAction Action(string id, string labelKey, Action execute) => new(id, SearchStrings.Table[labelKey], execute);
}
