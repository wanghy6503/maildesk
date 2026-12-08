using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 移動選擇器：可搜尋的目的地清單，選一個就把作用對象移過去並關閉。
/// </summary>
/// <remarks>
/// <para>
/// 全程可用鍵盤操作：輸入文字篩選、上下方向鍵移動反白、Enter 選擇、Esc 由覆蓋介面取消。
/// 關閉時焦點回到開啟它之前的元素，由外殼的覆蓋介面處理。
/// </para>
/// <para>
/// 接上 <see cref="Creation"/> 之後，輸入的名稱與作用對象帳號中的任何項目都不相同時，清單最後多一列「建立『名稱』並移動」：
/// 在最上層建立（需要連線），成功後移動並關閉；帳號不能建立時這一列停用並說明原因，建立失敗時選擇器保持開啟、就地顯示原因。
/// 反白可以移到這一列，Enter 一樣選擇它。
/// </para>
/// </remarks>
public sealed class MovePickerViewModel : OverlayViewModel
{
    private readonly IMailOperationFacts _facts;
    private readonly WorkspaceContext _workspace;
    private readonly IAnnouncer _announcer;
    private readonly MailOperationService _operations;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = StringTable.For<MailOperationStrings>();
    private IReadOnlyList<ThreadId> _threads = [];
    private IReadOnlyList<MoveTarget> _all = [];
    private string _searchText = string.Empty;
    private int _highlighted;
    private AccountFacts? _account;
    private string? _createError;
    private bool _isCreating;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="facts">作用對象所屬帳號的集合。</param>
    /// <param name="workspace">工作脈絡；目前的集合不列為目的地。</param>
    /// <param name="announcer">螢幕助讀程式；篩選的結果數會被朗讀。</param>
    /// <param name="operations">執行選出的搬移。</param>
    /// <param name="onFailure">搬移失敗時呼叫。</param>
    public MovePickerViewModel(
        IOverlayPresenter presenter,
        IMailOperationFacts facts,
        WorkspaceContext workspace,
        IAnnouncer announcer,
        MailOperationService operations,
        Action<Exception> onFailure)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(onFailure);
        _facts = facts;
        _workspace = workspace;
        _announcer = announcer;
        _operations = operations;
        _onFailure = onFailure;
    }

    public string Title => _text["Move.Title"];

    public string SearchPlaceholder => _text["Move.Search"];

    /// <summary>沒有任何目的地符合時的說明。</summary>
    public string EmptyText => _text["Move.Empty"];

    /// <summary>輸入的文字；比對名稱與完整路徑。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                Filter();
            }
        }
    }

    /// <summary>符合目前文字的目的地，依資料夾樹的顯示順序。</summary>
    public IReadOnlyList<MoveTarget> Items { get; private set; } = [];

    /// <summary>
    /// 反白的列索引，包含最後的建立列（索引是 <see cref="Items"/> 的數量）；沒有任何列時是 0。
    /// </summary>
    public int HighlightedIndex
    {
        get => _highlighted;
        set
        {
            int rows = Items.Count + (CreateRow is null ? 0 : 1);
            if (SetProperty(ref _highlighted, rows == 0 ? 0 : Math.Clamp(value, 0, rows - 1)))
            {
                OnHighlightChanged();
            }
        }
    }

    /// <summary>反白的目的地；清單是空的或反白在建立列上時為 <see langword="null"/>。</summary>
    public MoveTarget? Highlighted => HighlightedIndex < Items.Count ? Items[HighlightedIndex] : null;

    /// <summary>目的地清單中反白的索引，給清單控制項繫結；反白在建立列上時是 -1，設定負值不改變反白。</summary>
    public int ListHighlightedIndex
    {
        get => IsCreateRowHighlighted ? -1 : HighlightedIndex;
        set
        {
            if (value >= 0)
            {
                HighlightedIndex = value;
            }
        }
    }

    /// <summary>建立資料夾的入口；接上之前沒有建立列。</summary>
    public IPickerFolderCreation? Creation { get; set; }

    /// <summary>最後一列「建立『名稱』並移動」；輸入的名稱是空的、已有同名的項目或沒有建立的入口時為 <see langword="null"/>。</summary>
    public PickerCreateRow? CreateRow { get; private set; }

    /// <summary>反白在建立列上。</summary>
    public bool IsCreateRowHighlighted => CreateRow is not null && HighlightedIndex == Items.Count;

    /// <summary>建立列的狀態文字：鍵盤的反白停在這一列時讓輔助技術念出來，否則是空的。</summary>
    public string CreateRowStatus => IsCreateRowHighlighted ? _text["Picker.CurrentRow"] : string.Empty;

    /// <summary>建立失敗的原因，就地顯示在建立列旁；改變輸入的文字時清除。</summary>
    public string? CreateError
    {
        get => _createError;
        private set
        {
            if (SetProperty(ref _createError, value) && value is not null)
            {
                _announcer.Announce(value);
            }
        }
    }

    /// <summary>正在建立；期間不能再建立。</summary>
    public bool IsCreating
    {
        get => _isCreating;
        private set => SetProperty(ref _isCreating, value);
    }

    /// <summary>最近一次建立並移動；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>以這些討論串為作用對象開啟選擇器。</summary>
    public void Open(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        _threads = threads;
        Open();
    }

    /// <summary>上下方向鍵：移動反白，到邊界就停住。</summary>
    public void MoveHighlight(int delta) => HighlightedIndex += delta;

    /// <summary>選擇反白的項目（Enter）；反白在建立列上時建立並移動。</summary>
    public void ChooseHighlighted()
    {
        if (IsCreateRowHighlighted)
        {
            CreateAndMove();
        }
        else if (Highlighted is { } target)
        {
            Choose(target);
        }
    }

    /// <summary>建立列：在最上層建立輸入的名稱，成功後移過去並關閉；停用或正在建立時不做任何事。</summary>
    public void CreateAndMove()
    {
        if (CreateRow is not { IsEnabled: true } || IsCreating || Creation is not { } creation || _account is not { } account)
        {
            return;
        }

        CurrentWork = Observe(CreateAndMoveAsync(creation, account, SearchText.Trim()));
    }

    /// <summary>選一個目的地：送出搬移並關閉選擇器。</summary>
    public void Choose(MoveTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<ThreadId> threads = _threads;
        Close();
        var action = new MailAction(target.IsLabel ? MailActionKind.MoveToLabel : MailActionKind.MoveToFolder, target.Id);
        _ = Observe(_operations.RunAsync(action, threads, CancellationToken.None));
    }

    /// <summary>以作用對象所屬帳號目前的集合重新列出目的地。</summary>
    protected override void Refresh()
    {
        AccountFacts? account = _facts.AccountsOf(_threads).Values.FirstOrDefault();
        _account = account;
        _all = account is null
            ? []
            : MoveTargets.For(_facts.Collections(account.Id), account.UsesLabels, _workspace.CurrentView.Folder);
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        IsCreating = false;
        Filter();

        // 名稱的規則讀到之後，建立列才能檢查分隔字元
        if (Creation is { } creation && account is not null)
        {
            CurrentWork = Observe(PrepareAsync(creation, account.Id));
        }
    }

    private async Task PrepareAsync(IPickerFolderCreation creation, AccountId account)
    {
        await creation.PrepareAsync(account, CancellationToken.None);
        UpdateCreateRow();
    }

    private async Task CreateAndMoveAsync(IPickerFolderCreation creation, AccountFacts account, string name)
    {
        IsCreating = true;
        CreateError = null;
        _announcer.Announce(FolderManagementStrings.Table.Format("Picker.Creating", name));
        PickerCreation result = await creation.CreateAsync(account.Id, name, CancellationToken.None);
        IsCreating = false;
        if (result.Created is not { } created)
        {
            // 選擇器保持開啟，使用者可以改名稱再試或改選其他目的地
            CreateError = FolderManagementStrings.Table.Format("Picker.CreateFailed", name, result.Error);
            return;
        }

        Choose(new MoveTarget(created, name, name, account.UsesLabels));
    }

    private void Filter()
    {
        Items = MoveTargets.Matching(_all, SearchText);
        OnPropertyChanged(nameof(Items));
        CreateError = null;
        UpdateCreateRow();
        HighlightedIndex = 0;
        OnHighlightChanged();
        _announcer.Announce(_text.Format("Picker.Results", Items.Count));
    }

    /// <summary>輸入的名稱與帳號中的任何項目都不相同（不分大小寫）時才有建立列。</summary>
    private void UpdateCreateRow()
    {
        string name = SearchText.Trim();
        CreateRow = Creation is { } creation && _account is { } account && name.Length > 0 && !FolderCreateRows.NameExists(_facts.Collections(account.Id), name)
            ? FolderCreateRows.Row(creation, account.Id, name, "Picker.CreateAndMove")
            : null;
        OnPropertyChanged(nameof(CreateRow));
        HighlightedIndex = _highlighted;
        OnHighlightChanged();
    }

    private void OnHighlightChanged()
    {
        OnPropertyChanged(nameof(Highlighted));
        OnPropertyChanged(nameof(IsCreateRowHighlighted));
        OnPropertyChanged(nameof(CreateRowStatus));
        OnPropertyChanged(nameof(ListHighlightedIndex));
    }

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 選擇器不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
