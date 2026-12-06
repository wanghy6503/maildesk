using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Search;

/// <summary>資料夾窗格「已儲存的搜尋」區段中的一項。</summary>
public sealed class SavedSearchItemViewModel : ObservableObject
{
    private SavedSearch _search;
    private string _detail;
    private bool _isCurrent;

    internal SavedSearchItemViewModel(SavedSearch search, string detail)
    {
        _search = search;
        _detail = detail;
    }

    public SavedSearchId Id => _search.Id;

    public string Name => _search.Name;

    public string QueryText => _search.QueryText;

    /// <summary>範圍的說明，例如「收件匣．青嶼科技」；顯示在工具提示並由輔助名稱讀出。</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>目前的檢視就是這個搜尋的結果。</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }

    internal SavedSearch Search => _search;

    /// <summary>輔助技術與清單容器讀出的名稱。</summary>
    public override string ToString() => Name;

    internal void Update(SavedSearch search, string detail)
    {
        if (_search != search)
        {
            _search = search;
            OnPropertyChanged(string.Empty);
        }

        Detail = detail;
    }
}

/// <summary>
/// 已儲存的搜尋：「儲存這個搜尋」、資料夾窗格的區段（有項目時才顯示）、開啟、重新命名、刪除與調整順序。
/// 開啟就是在儲存的範圍執行儲存的查詢（進入搜尋結果，加入返回堆疊）；範圍中的帳號或資料夾已不存在時先說明，
/// 讓使用者改為所有郵件或刪除。已儲存的搜尋只存在這台電腦。
/// </summary>
/// <remarks>所有成員都必須在介面執行緒上呼叫；保存的變動通知經由建構時指定的同步內容轉到介面執行緒。</remarks>
public sealed class SavedSearchesViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly SearchBarViewModel _bar;
    private readonly ISavedSearchStore? _store;
    private readonly ConfirmationService _confirmations;
    private readonly ToastService _toasts;
    private readonly IOverlayPresenter _overlays;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<SavedSearchId, SavedSearchItemViewModel> _byId = [];
    private readonly StringTable _text = SearchStrings.Table;

    /// <param name="workspace">工作脈絡：目前的檢視與搜尋的進入。</param>
    /// <param name="bar">搜尋欄：導覽的快照（範圍是否仍然存在、範圍的名稱）。</param>
    /// <param name="store">已儲存的搜尋；沒有時（範例資料）區段永遠是空的，「儲存這個搜尋」不可用。</param>
    /// <param name="confirmations">範圍已不存在時的說明與選擇。</param>
    /// <param name="toasts">儲存與刪除之後的短暫通知。</param>
    /// <param name="overlays">重新命名的名稱輸入。</param>
    /// <param name="uiContext">保存的變動通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取或寫入非預期的失敗。</param>
    public SavedSearchesViewModel(
        WorkspaceContext workspace,
        SearchBarViewModel bar,
        ISavedSearchStore? store,
        ConfirmationService confirmations,
        ToastService toasts,
        IOverlayPresenter overlays,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(overlays);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _workspace = workspace;
        _bar = bar;
        _store = store;
        _confirmations = confirmations;
        _toasts = toasts;
        _overlays = overlays;
        _ui = uiContext;
        _onFailure = onFailure;
        _workspace.ViewChanged += OnViewChanged;
        _bar.PropertyChanged += OnBarChanged;
        if (_store is not null)
        {
            _store.Changed += OnStoreChanged;
        }
    }

    /// <summary>區段的標題。</summary>
    public string SectionTitle => _text["Saved.Section"];

    /// <summary>區段標題的說明：已儲存的搜尋只存在這台電腦。</summary>
    public string SectionHelp => _text["Saved.SectionHelp"];

    /// <summary>已儲存的搜尋，依使用者排定的順序；資料改變時重用既有的項目。</summary>
    public ObservableCollection<SavedSearchItemViewModel> Items { get; } = [];

    /// <summary>有已儲存的搜尋；沒有時區段不顯示。</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>最近一次讀取或操作；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>「儲存這個搜尋」此刻不可用的原因；可用時為 <see langword="null"/>。</summary>
    public string? SaveUnavailableReason =>
        _store is null ? SearchStrings.Table["Save.Unavailable.NoStore"]
        : !_workspace.CurrentView.IsSearch ? SearchStrings.Table["Save.Unavailable.NotSearch"]
        : null;

    /// <summary>把「儲存這個搜尋」綁定到 <see cref="SaveCurrent"/>。</summary>
    public void BindCommand(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.SaveSearch, _ => SaveCurrent());
    }

    /// <summary>命令在作用對象之外的不可用原因（工作脈絡轉給這裡）；不是「儲存這個搜尋」或可用時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId) => commandId == CommandIds.SaveSearch ? SaveUnavailableReason : null;

    /// <summary>讀取已儲存的搜尋；之後保存改變時自動更新。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        CurrentWork = LoadAsync(cancellationToken);
        return CurrentWork;
    }

    /// <summary>
    /// 儲存目前的搜尋：查詢文字與範圍，預設名稱是查詢文字。完成後以短暫通知說明，通知的動作是重新命名。
    /// 不可用時（見 <see cref="SaveUnavailableReason"/>）不做任何事。
    /// </summary>
    public void SaveCurrent()
    {
        if (SaveUnavailableReason is not null)
        {
            return;
        }

        MailboxView view = _workspace.CurrentView;
        CurrentWork = Observe(SaveAsync(view.SearchText, SearchScopes.Of(view)));
    }

    /// <summary>
    /// 開啟：在儲存的範圍執行儲存的查詢。範圍中的帳號或資料夾已不存在時先詢問：改為所有郵件（並保存新的範圍）、刪除，或取消。
    /// </summary>
    public void Open(SavedSearchItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        SavedSearch search = item.Search;
        if (_bar.Directory is not { } directory || SearchScopes.Exists(search.Scope, directory))
        {
            _workspace.Search(search.Scope with { SearchText = search.QueryText });
            return;
        }

        CurrentWork = Observe(OpenMissingAsync(search));
    }

    /// <summary>開啟名稱輸入以重新命名。</summary>
    public void Rename(SavedSearchItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_store is null)
        {
            return;
        }

        new SavedSearchNameViewModel(_overlays, _store, _onFailure).Open(item.Search);
    }

    /// <summary>刪除，完成後以短暫通知說明。</summary>
    public void Delete(SavedSearchItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        CurrentWork = Observe(DeleteAsync(item.Search));
    }

    /// <summary>上移一個位置；已在最前面時不做任何事。</summary>
    public void MoveUp(SavedSearchItemViewModel item) => Move(item, -1);

    /// <summary>下移一個位置；已在最後面時不做任何事。</summary>
    public void MoveDown(SavedSearchItemViewModel item) => Move(item, 1);

    /// <summary>可以上移（不在最前面）。</summary>
    public bool CanMoveUp(SavedSearchItemViewModel item) => Items.IndexOf(item) > 0;

    /// <summary>可以下移（不在最後面）。</summary>
    public bool CanMoveDown(SavedSearchItemViewModel item) => Items.IndexOf(item) is int index && index >= 0 && index < Items.Count - 1;

    public void Dispose()
    {
        _workspace.ViewChanged -= OnViewChanged;
        _bar.PropertyChanged -= OnBarChanged;
        if (_store is not null)
        {
            _store.Changed -= OnStoreChanged;
        }
    }

    private void Move(SavedSearchItemViewModel item, int delta)
    {
        ArgumentNullException.ThrowIfNull(item);
        int index = Items.IndexOf(item);
        int target = index + delta;
        if (_store is null || index < 0 || target < 0 || target >= Items.Count)
        {
            return;
        }

        CurrentWork = Observe(MoveAsync(item.Id, target));
    }

    private async Task MoveAsync(SavedSearchId id, int index)
    {
        await _store!.MoveAsync(id, index);
        await LoadAsync(CancellationToken.None);
    }

    private async Task SaveAsync(string query, MailboxView scope)
    {
        SavedSearch saved = await _store!.CreateAsync(query, query, scope);
        await LoadAsync(CancellationToken.None);
        var rename = new FeedbackAction(
            SearchStrings.Table["Saved.Rename"],
            () =>
            {
                new SavedSearchNameViewModel(_overlays, _store, _onFailure).Open(saved);
                return Task.CompletedTask;
            },
            _onFailure);
        _toasts.Show(new Toast(SearchStrings.Table.Format("Saved.Done", saved.Name), rename));
    }

    private async Task DeleteAsync(SavedSearch search)
    {
        if (_store is null)
        {
            return;
        }

        if (await _store.DeleteAsync(search.Id))
        {
            _toasts.Show(new Toast(SearchStrings.Table.Format("Saved.Deleted", search.Name)));
        }

        await LoadAsync(CancellationToken.None);
    }

    private async Task OpenMissingAsync(SavedSearch search)
    {
        ConfirmationResult result = await _confirmations.ConfirmAsync(new ConfirmationRequest(
            SearchStrings.Table["Saved.Missing.Title"],
            SearchStrings.Table.Format("Saved.Missing.Message", search.Name),
            SearchStrings.Table["Saved.Missing.AllMail"])
        {
            SecondaryText = SearchStrings.Table["Saved.Missing.Delete"],
        });

        switch (result.Choice)
        {
            case ConfirmationChoice.Primary:
                MailboxView allMail = new MailboxView(MailboxViewKind.AllMail)
                {
                    Filter = search.Scope.Filter,
                    SearchIncludesTrashAndSpam = search.Scope.SearchIncludesTrashAndSpam,
                };
                if (_store is not null)
                {
                    await _store.ChangeScopeAsync(search.Id, allMail);
                }

                _workspace.Search(allMail with { SearchText = search.QueryText });
                await LoadAsync(CancellationToken.None);
                break;
            case ConfirmationChoice.Secondary:
                await DeleteAsync(search);
                break;
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SavedSearch> searches = _store is null ? [] : await _store.ListAsync(cancellationToken);
        List<SavedSearchItemViewModel> items = [];
        foreach (SavedSearch search in searches)
        {
            string detail = SearchScopes.Describe(search.Scope, _bar.Directory);
            if (_byId.TryGetValue(search.Id, out SavedSearchItemViewModel? item))
            {
                item.Update(search, detail);
            }
            else
            {
                item = new SavedSearchItemViewModel(search, detail);
                _byId[search.Id] = item;
            }

            items.Add(item);
        }

        foreach (SavedSearchId gone in _byId.Keys.Where(id => !items.Exists(item => item.Id == id)).ToList())
        {
            _byId.Remove(gone);
        }

        bool had = HasItems;
        if (!Items.SequenceEqual(items))
        {
            Items.Clear();
            foreach (SavedSearchItemViewModel item in items)
            {
                Items.Add(item);
            }
        }

        if (had != HasItems)
        {
            OnPropertyChanged(nameof(HasItems));
        }

        UpdateCurrent();
    }

    private void UpdateCurrent()
    {
        MailboxView view = _workspace.CurrentView;
        foreach (SavedSearchItemViewModel item in Items)
        {
            item.IsCurrent = view.IsSearch && view == (item.Search.Scope with { SearchText = item.QueryText });
        }
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        UpdateCurrent();
        OnPropertyChanged(nameof(SaveUnavailableReason));
    }

    // 導覽改變時範圍的名稱可能改變（帳號或資料夾更名、被移除）
    private void OnBarChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchBarViewModel.ScopeChips))
        {
            foreach (SavedSearchItemViewModel item in Items)
            {
                item.Update(item.Search, SearchScopes.Describe(item.Search.Scope, _bar.Directory));
            }
        }
    }

    private void OnStoreChanged(object? sender, EventArgs e) => _ui.Post(_ => CurrentWork = Observe(LoadAsync(CancellationToken.None)), null);

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 窗格不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
