using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Folders;

/// <summary>名稱輸入的用途。</summary>
public enum FolderNameMode
{
    /// <summary>新增資料夾或標籤。</summary>
    Create,

    /// <summary>重新命名資料夾或標籤。</summary>
    Rename,
}

/// <summary>
/// 新增與重新命名的名稱輸入：輸入時就地檢查名稱，送出後等待伺服器的結果並顯示進度；
/// 伺服器拒絕時就地顯示原因、保持開啟讓使用者修改後重試，成功時關閉並以短暫通知說明。
/// </summary>
/// <remarks>
/// <para>
/// 名稱的規則（分隔字元、同一層已有的名稱）在開啟時讀取；讀到之前只檢查名稱是否為空。
/// 全程可用鍵盤操作：Enter 送出、Esc 由覆蓋介面取消。關閉時焦點回到開啟它之前的元素，由外殼處理。
/// </para>
/// <para>只能在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class FolderNameViewModel : OverlayViewModel
{
    private readonly IFolderManagement _management;
    private readonly SyncStatusViewModel _status;
    private readonly ToastService _toasts;
    private readonly IAnnouncer _announcer;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = FolderManagementStrings.Table;
    private AccountId _account;
    private FolderId? _parent;
    private FolderId? _collection;
    private string _currentName = string.Empty;
    private bool _isLabel;
    private FolderNamingRules? _rules;
    private string _name = string.Empty;
    private bool _edited;
    private string? _nameError;
    private string? _serverError;
    private bool _isBusy;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="management">資料夾與標籤管理。</param>
    /// <param name="status">帳號的同步狀態；帳號沒有連線的失敗以它說明。</param>
    /// <param name="toasts">成功時的短暫通知。</param>
    /// <param name="announcer">螢幕助讀程式；進度與就地顯示的錯誤會被朗讀。</param>
    /// <param name="onFailure">非預期的失敗（讀取規則、寫入）時呼叫。</param>
    public FolderNameViewModel(
        IOverlayPresenter presenter,
        IFolderManagement management,
        SyncStatusViewModel status,
        ToastService toasts,
        IAnnouncer announcer,
        Action<Exception> onFailure)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(onFailure);
        _management = management;
        _status = status;
        _toasts = toasts;
        _announcer = announcer;
        _onFailure = onFailure;
        SubmitCommand = new RelayCommand(Submit);
    }

    public FolderNameMode Mode { get; private set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>標題下的說明：新增時是位置，重新命名時是目前的名稱。</summary>
    public string Description { get; private set; } = string.Empty;

    public string NameLabel => _text["Name.Label"];

    /// <summary>送出按鈕的文字，說明結果（「建立」、「重新命名」）。</summary>
    public string SubmitText => _text[Mode == FolderNameMode.Create ? "Create.Submit" : "Rename.Submit"];

    public string CancelText => _text["Cancel"];

    /// <summary>輸入的名稱；每次改變都就地檢查，並清除上一次伺服器的錯誤。</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _edited = true;
                ServerError = null;
                Validate();

                // 名稱一直沒有問題時錯誤訊息不會改變，可否送出卻隨名稱是否空白而改變，所以每次都通知
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    /// <summary>名稱的問題，顯示在輸入框旁；沒有問題時為 <see langword="null"/>。</summary>
    public string? NameError
    {
        get => _nameError;
        private set
        {
            if (SetProperty(ref _nameError, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    /// <summary>伺服器或連線的失敗，顯示在對話框中；沒有時為 <see langword="null"/>。</summary>
    public string? ServerError
    {
        get => _serverError;
        private set
        {
            if (SetProperty(ref _serverError, value) && value is not null)
            {
                _announcer.Announce(value);
            }
        }
    }

    /// <summary>正在等待伺服器；期間不能再送出。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    /// <summary>等待時的說明。</summary>
    public string BusyText => _text[Mode == FolderNameMode.Create ? "Create.Working" : "Rename.Working"];

    public bool CanSubmit => !IsBusy && NameError is null && Name.Trim().Length > 0;

    public IRelayCommand SubmitCommand { get; }

    /// <summary>最近一次讀取規則或送出；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>建立成功時新集合的識別碼；其他情形為 <see langword="null"/>。</summary>
    public FolderId? Created { get; private set; }

    /// <summary>開啟新增：在帳號的最上層或某個集合之下。</summary>
    /// <param name="account">帳號。</param>
    /// <param name="parent">上層的集合；建立在最上層時為 <see langword="null"/>。</param>
    /// <param name="isLabel">帳號使用標籤，建立的是標籤。</param>
    /// <param name="location">位置的名稱：最上層時是帳號的名稱，否則是上層的名稱。</param>
    public void OpenForCreate(AccountId account, FolderId? parent, bool isLabel, string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        Mode = FolderNameMode.Create;
        _account = account;
        _parent = parent;
        _collection = null;
        _currentName = string.Empty;
        _isLabel = isLabel;
        Title = _text[isLabel ? "Create.LabelTitle" : "Create.Title"];
        Description = _text.Format(parent is null ? "Create.TopLevel" : "Create.Under", location);
        Open();
    }

    /// <summary>開啟重新命名：輸入框先放目前的名稱。</summary>
    /// <param name="account">帳號。</param>
    /// <param name="collection">要更名的集合。</param>
    /// <param name="parent">它的上層集合；在最上層時為 <see langword="null"/>。名稱的規則以這一層檢查。</param>
    /// <param name="currentName">目前的名稱（路徑的最後一段）。</param>
    /// <param name="isLabel">是標籤而不是資料夾。</param>
    public void OpenForRename(AccountId account, FolderId collection, FolderId? parent, string currentName, bool isLabel)
    {
        ArgumentNullException.ThrowIfNull(currentName);
        Mode = FolderNameMode.Rename;
        _account = account;
        _parent = parent;
        _collection = collection;
        _currentName = currentName;
        _isLabel = isLabel;
        Title = _text[isLabel ? "Rename.LabelTitle" : "Rename.Title"];
        Description = _text.Format("Rename.Current", currentName);
        Open();
    }

    /// <summary>送出（Enter）：名稱有問題或正在等待時不做任何事。</summary>
    public void Submit()
    {
        if (!_edited)
        {
            // 沒有輸入就按下送出時，空白的名稱這時才說明
            _edited = true;
            Validate();
        }

        if (!CanSubmit)
        {
            return;
        }

        CurrentWork = Observe(SubmitAsync());
    }

    protected override void Refresh()
    {
        _rules = null;
        _edited = false;
        _name = Mode == FolderNameMode.Rename ? _currentName : string.Empty;
        _nameError = null;
        _serverError = null;
        _isBusy = false;
        Created = null;
        OnPropertyChanged(string.Empty);
        CurrentWork = Observe(LoadRulesAsync());
    }

    private async Task LoadRulesAsync()
    {
        _rules = await _management.GetNamingRulesAsync(_account, _parent, CancellationToken.None);
        Validate();
    }

    private void Validate()
    {
        if (!_edited && Mode == FolderNameMode.Create)
        {
            NameError = null;
            return;
        }

        // 重新命名時自己的名稱不算重複
        IEnumerable<string> siblings = _rules?.Siblings ?? [];
        if (Mode == FolderNameMode.Rename)
        {
            siblings = WithoutFirst(siblings, _currentName);
        }

        NameError = FolderNames.Check(Name, _rules?.Separator, siblings) is { } problem
            ? FolderText.NameProblem(problem, _rules?.Separator)
            : null;
    }

    private async Task SubmitAsync()
    {
        string name = Name.Trim();
        if (Mode == FolderNameMode.Rename && string.Equals(name, _currentName, StringComparison.Ordinal))
        {
            Close();
            return;
        }

        IsBusy = true;
        _announcer.Announce(BusyText);
        FolderCommandResult result;
        try
        {
            result = Mode == FolderNameMode.Create
                ? await _management.CreateAsync(_account, _parent, name, CancellationToken.None)
                : await _management.RenameAsync(_collection!.Value, name, CancellationToken.None);
        }
        catch (ArgumentException)
        {
            // 規則在讀取之後改變了（例如同一層剛出現同名的項目）：重新讀取並就地說明
            IsBusy = false;
            await LoadRulesAsync();
            ServerError = NameError ?? _text["Failure.NameRejected"];
            return;
        }
        catch (InvalidOperationException)
        {
            // 上層或集合在對話框開著的期間被刪除或改變了用途
            IsBusy = false;
            ServerError = _text["Failure.NotFound"];
            return;
        }

        IsBusy = false;
        if (result.Failure is { } failure)
        {
            ServerError = FolderText.Failure(failure, _status.For(_account));
            return;
        }

        Created = result.Collection;
        Close();
        string done = Mode == FolderNameMode.Create
            ? _text.Format(_isLabel ? "Done.CreateLabel" : "Done.Create", name)
            : _text.Format("Done.Rename", name);
        _toasts.Show(new Toast(done));
    }

    private static IEnumerable<string> WithoutFirst(IEnumerable<string> names, string name)
    {
        bool skipped = false;
        foreach (string candidate in names)
        {
            if (!skipped && string.Equals(candidate, name, StringComparison.Ordinal))
            {
                skipped = true;
                continue;
            }

            yield return candidate;
        }
    }

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 對話框不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            IsBusy = false;
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
