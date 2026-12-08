using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Operations;

/// <summary>作用對象目前帶有哪一個標籤，供標籤選擇器顯示三態。</summary>
public interface IThreadLabels
{
    /// <summary>
    /// 這些討論串之中，每個標籤有幾個帶有它；沒有列出的標籤表示都沒有帶。
    /// 討論串以投影後的有效標籤計算，所以剛送出的加上或去掉標籤立刻反映在結果中。
    /// </summary>
    ValueTask<IReadOnlyDictionary<FolderId, int>> CountAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken);
}

/// <summary>一個標籤在作用對象上的狀態。</summary>
public enum LabelState
{
    /// <summary>作用對象都沒有這個標籤。</summary>
    None,

    /// <summary>部分作用對象帶有這個標籤。</summary>
    Some,

    /// <summary>作用對象全部帶有這個標籤。</summary>
    All,
}

/// <summary>標籤選擇器中的一個標籤。</summary>
/// <param name="Id">標籤。</param>
/// <param name="Name">顯示名稱。</param>
/// <param name="State">在作用對象上的狀態。</param>
public sealed record LabelChoice(FolderId Id, string Name, LabelState State)
{
    /// <summary>三態的說明文字，供輔助技術讀出。</summary>
    public string StateText => StringTable.For<MailOperationStrings>()["Label.State." + State];

    /// <summary>勾選方塊的三態：全部帶有是勾選、部分帶有是不確定、都沒有是未勾選。</summary>
    public bool? IsChecked => State switch
    {
        LabelState.All => true,
        LabelState.Some => null,
        _ => false,
    };
}

/// <summary>
/// 標籤選擇器：列出使用標籤的帳號的一般標籤，每個以三態顯示作用對象全部帶有、部分帶有或都沒有。
/// 點擊部分或都沒有的標籤就全部加上，點擊全部帶有的就全部去掉；選擇器開著時可以連續改多個，
/// 每次點擊是一個批次。
/// </summary>
/// <remarks>
/// <para>
/// 全程可用鍵盤操作：輸入文字篩選、上下方向鍵移動反白、Enter 切換、Esc 由覆蓋介面關閉。
/// 關閉時焦點回到開啟它之前的元素，由外殼的覆蓋介面處理。
/// </para>
/// <para>
/// 接上 <see cref="Creation"/> 之後，輸入的名稱與帳號中的任何項目都不相同時，清單最後多一列「建立『名稱』並套用」：
/// 在最上層建立標籤（需要連線），成功後加到作用對象上，選擇器保持開啟；帳號不能建立時這一列停用並說明原因，
/// 建立失敗時就地顯示原因。反白可以移到這一列，Enter 一樣選擇它。
/// </para>
/// </remarks>
public sealed class LabelPickerViewModel : OverlayViewModel
{
    private readonly IMailOperationFacts _facts;
    private readonly IThreadLabels _labels;
    private readonly IAnnouncer _announcer;
    private readonly MailOperationService _operations;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = StringTable.For<MailOperationStrings>();
    private IReadOnlyList<ThreadId> _threads = [];
    private IReadOnlyList<LabelChoice> _all = [];
    private string _searchText = string.Empty;
    private int _highlighted;
    private AccountFacts? _account;
    private string? _createError;
    private bool _isCreating;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="facts">作用對象所屬帳號的集合。</param>
    /// <param name="labels">作用對象目前帶有的標籤。</param>
    /// <param name="announcer">螢幕助讀程式；篩選的結果數會被朗讀。</param>
    /// <param name="operations">執行加上或去掉標籤。</param>
    /// <param name="onFailure">讀取或寫入失敗時呼叫。</param>
    public LabelPickerViewModel(
        IOverlayPresenter presenter,
        IMailOperationFacts facts,
        IThreadLabels labels,
        IAnnouncer announcer,
        MailOperationService operations,
        Action<Exception> onFailure)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(onFailure);
        _facts = facts;
        _labels = labels;
        _announcer = announcer;
        _operations = operations;
        _onFailure = onFailure;
    }

    public string Title => _text["Label.Title"];

    public string SearchPlaceholder => _text["Label.Search"];

    /// <summary>沒有任何標籤符合時的說明。</summary>
    public string EmptyText => _text["Label.Empty"];

    /// <summary>輸入的文字；比對標籤的名稱。</summary>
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

    /// <summary>符合目前文字的標籤，依資料夾窗格的顯示順序。</summary>
    public IReadOnlyList<LabelChoice> Items { get; private set; } = [];

    /// <summary>反白的列索引，包含最後的建立列（索引是 <see cref="Items"/> 的數量）；沒有任何列時是 0。</summary>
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

    /// <summary>反白的標籤；清單是空的或反白在建立列上時為 <see langword="null"/>。</summary>
    public LabelChoice? Highlighted => HighlightedIndex < Items.Count ? Items[HighlightedIndex] : null;

    /// <summary>標籤清單中反白的索引，給清單控制項繫結；反白在建立列上時是 -1，設定負值不改變反白。</summary>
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

    /// <summary>建立標籤的入口；接上之前沒有建立列。</summary>
    public IPickerFolderCreation? Creation { get; set; }

    /// <summary>最後一列「建立『名稱』並套用」；輸入的名稱是空的、已有同名的項目或沒有建立的入口時為 <see langword="null"/>。</summary>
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

    /// <summary>最近一次讀取或套用；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>三態的說明文字，供輔助技術讀出。</summary>
    public string StateText(LabelState state) => _text["Label.State." + state];

    /// <summary>以這些討論串為作用對象開啟選擇器。</summary>
    public void Open(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        _threads = threads;
        Open();
    }

    /// <summary>上下方向鍵：移動反白，到邊界就停住。</summary>
    public void MoveHighlight(int delta) => HighlightedIndex += delta;

    /// <summary>切換反白的標籤（Enter）；反白在建立列上時建立並套用。</summary>
    public void ToggleHighlighted()
    {
        if (IsCreateRowHighlighted)
        {
            CreateAndApply();
        }
        else if (Highlighted is { } label)
        {
            Toggle(label);
        }
    }

    /// <summary>建立列：在最上層建立輸入的名稱，成功後加到作用對象上；停用或正在建立時不做任何事。</summary>
    public void CreateAndApply()
    {
        if (CreateRow is not { IsEnabled: true } || IsCreating || Creation is not { } creation || _account is not { } account)
        {
            return;
        }

        CurrentWork = Observe(CreateAndApplyAsync(creation, account.Id, SearchText.Trim()));
    }

    /// <summary>
    /// 切換一個標籤：全部帶有的就全部去掉，否則全部加上。選擇器不關閉，之後再讀一次狀態。
    /// </summary>
    public void Toggle(LabelChoice label)
    {
        ArgumentNullException.ThrowIfNull(label);
        CurrentWork = Observe(ApplyAsync(label));
    }

    /// <summary>重新讀取作用對象所屬帳號的標籤與它們的狀態。</summary>
    protected override void Refresh()
    {
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        CurrentWork = Observe(ReloadAsync());
    }

    private async Task ApplyAsync(LabelChoice label)
    {
        MailActionKind kind = label.State == LabelState.All ? MailActionKind.RemoveLabel : MailActionKind.AddLabel;
        await _operations.RunAsync(new MailAction(kind, label.Id), _threads, CancellationToken.None);
        await ReloadAsync();
    }

    private async Task CreateAndApplyAsync(IPickerFolderCreation creation, AccountId account, string name)
    {
        IsCreating = true;
        CreateError = null;
        _announcer.Announce(FolderManagementStrings.Table.Format("Picker.Creating", name));
        PickerCreation result = await creation.CreateAsync(account, name, CancellationToken.None);
        IsCreating = false;
        if (result.Created is not { } created)
        {
            CreateError = FolderManagementStrings.Table.Format("Picker.CreateFailed", name, result.Error);
            return;
        }

        // 新的標籤加到作用對象上；選擇器保持開啟，清空輸入後列出包含新標籤的清單
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        await _operations.RunAsync(new MailAction(MailActionKind.AddLabel, created), _threads, CancellationToken.None);
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        AccountFacts? account = _facts.AccountsOf(_threads).Values.FirstOrDefault(facts => facts.UsesLabels);
        _account = account;
        if (account is null)
        {
            _all = [];
            Filter();
            return;
        }

        if (Creation is { } creation)
        {
            await creation.PrepareAsync(account.Id, CancellationToken.None);
        }

        IReadOnlyDictionary<FolderId, int> counts = await _labels.CountAsync(_threads, CancellationToken.None);
        _all = [.. GeneralLabels(_facts.Collections(account.Id)).Select(folder => new LabelChoice(
            folder.Id,
            FolderNodeViewModel.DisplayName(folder),
            State(counts.GetValueOrDefault(folder.Id), _threads.Count)))];
        Filter();
    }

    /// <summary>一般標籤，依資料夾樹的顯示順序；有角色的集合與資料夾不在標籤選擇器中。</summary>
    private static IEnumerable<MailFolder> GeneralLabels(IReadOnlyList<MailFolder> collections) =>
        collections.SelectMany(folder => GeneralLabels(folder.Children).Prepend(folder))
            .Where(folder => folder is { IsLabel: true, Role: FolderRole.General });

    private static LabelState State(int carrying, int total) =>
        carrying == 0 ? LabelState.None : carrying >= total ? LabelState.All : LabelState.Some;

    private void Filter()
    {
        string trimmed = SearchText.Trim();
        Items = trimmed.Length == 0
            ? _all
            : [.. _all.Where(label => label.Name.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))];
        OnPropertyChanged(nameof(Items));
        UpdateCreateRow();
        _announcer.Announce(_text.Format("Picker.Results", Items.Count));
    }

    /// <summary>輸入的名稱與帳號中的任何項目都不相同（不分大小寫）時才有建立列。</summary>
    private void UpdateCreateRow()
    {
        string name = SearchText.Trim();
        PickerCreateRow? row = Creation is { } creation && _account is { } account && name.Length > 0 && !FolderCreateRows.NameExists(_facts.Collections(account.Id), name)
            ? FolderCreateRows.Row(creation, account.Id, name, "Picker.CreateAndApply")
            : null;
        if (row != CreateRow)
        {
            CreateRow = row;
            CreateError = null;
            OnPropertyChanged(nameof(CreateRow));
        }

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
