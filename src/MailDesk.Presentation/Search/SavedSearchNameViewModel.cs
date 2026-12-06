using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Search;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Search;

/// <summary>
/// 重新命名已儲存的搜尋：輸入框先放目前的名稱，空白的名稱就地說明；Enter 送出、Esc 由覆蓋介面取消。
/// 關閉時焦點回到開啟它之前的元素，由外殼處理。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public sealed class SavedSearchNameViewModel : OverlayViewModel
{
    private readonly ISavedSearchStore _store;
    private readonly StringTable _text = SearchStrings.Table;
    private readonly Action<Exception> _onFailure;
    private SavedSearch? _search;
    private string _name = string.Empty;
    private bool _edited;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="store">已儲存的搜尋。</param>
    /// <param name="onFailure">寫入非預期的失敗。</param>
    public SavedSearchNameViewModel(IOverlayPresenter presenter, ISavedSearchStore store, Action<Exception> onFailure)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(onFailure);
        _store = store;
        _onFailure = onFailure;
        SubmitCommand = new RelayCommand(Submit);
    }

    public string Title => _text["Rename.Title"];

    /// <summary>標題下的說明：這個搜尋的查詢。</summary>
    public string Description => _search is null ? string.Empty : SearchStrings.Table.Format("Rename.Description", _search.QueryText);

    public string NameLabel => _text["Rename.Label"];

    public string SubmitText => _text["Rename.Submit"];

    public string CancelText => _text["Rename.Cancel"];

    /// <summary>輸入的名稱。</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _edited = true;
                OnPropertyChanged(nameof(NameError));
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    /// <summary>名稱的問題，顯示在輸入框旁；沒有問題或還沒有輸入時為 <see langword="null"/>。</summary>
    public string? NameError => _edited && Name.Trim().Length == 0 ? SearchStrings.Table["Rename.Empty"] : null;

    public bool CanSubmit => Name.Trim().Length > 0;

    public IRelayCommand SubmitCommand { get; }

    /// <summary>最近一次送出；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>開啟，輸入框先放目前的名稱。</summary>
    public void Open(SavedSearch search)
    {
        ArgumentNullException.ThrowIfNull(search);
        _search = search;
        Open();
    }

    /// <summary>送出（Enter）：名稱是空白時就地說明而不關閉；名稱沒有改變時直接關閉。</summary>
    public void Submit()
    {
        _edited = true;
        OnPropertyChanged(nameof(NameError));
        if (!CanSubmit || _search is null)
        {
            return;
        }

        string name = Name.Trim();
        Close();
        if (!string.Equals(name, _search.Name, StringComparison.Ordinal))
        {
            CurrentWork = RenameAsync(_search.Id, name);
        }
    }

    protected override void Refresh()
    {
        _name = _search?.Name ?? string.Empty;
        _edited = false;
        OnPropertyChanged(string.Empty);
    }

    private async Task RenameAsync(SavedSearchId id, string name)
    {
        try
        {
            await _store.RenameAsync(id, name);
        }
#pragma warning disable CA1031 // 對話框已關閉；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
