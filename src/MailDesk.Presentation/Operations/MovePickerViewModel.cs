using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 移動選擇器：可搜尋的目的地清單，選一個就把作用對象移過去並關閉。
/// </summary>
/// <remarks>
/// <para>
/// 全程可用鍵盤操作：輸入文字篩選、上下方向鍵移動反白、Enter 選擇、Esc 由覆蓋介面取消。
/// 關閉時焦點依 2.5 第 6 點回到開啟它之前的元素，由外殼的覆蓋介面處理。
/// </para>
/// <para>
/// 「建立並移動」需要資料夾的建立，屬於資料夾與標籤管理；加入時是清單最後多一列，
/// 其餘的篩選與選擇都不必改。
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

    /// <summary>反白的項目索引；清單是空的時是 0。</summary>
    public int HighlightedIndex
    {
        get => _highlighted;
        set
        {
            if (SetProperty(ref _highlighted, Items.Count == 0 ? 0 : Math.Clamp(value, 0, Items.Count - 1)))
            {
                OnPropertyChanged(nameof(Highlighted));
            }
        }
    }

    /// <summary>反白的項目；清單是空的時為 <see langword="null"/>。</summary>
    public MoveTarget? Highlighted => Items.Count == 0 ? null : Items[HighlightedIndex];

    /// <summary>以這些討論串為作用對象開啟選擇器。</summary>
    public void Open(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        _threads = threads;
        Open();
    }

    /// <summary>上下方向鍵：移動反白，到邊界就停住。</summary>
    public void MoveHighlight(int delta) => HighlightedIndex += delta;

    /// <summary>選擇反白的項目（Enter）。</summary>
    public void ChooseHighlighted()
    {
        if (Highlighted is { } target)
        {
            Choose(target);
        }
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
        _all = account is null
            ? []
            : MoveTargets.For(_facts.Collections(account.Id), account.UsesLabels, _workspace.CurrentView.Folder);
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        Filter();
    }

    private void Filter()
    {
        Items = MoveTargets.Matching(_all, SearchText);
        OnPropertyChanged(nameof(Items));
        HighlightedIndex = 0;
        OnPropertyChanged(nameof(Highlighted));
        _announcer.Announce(_text.Format("Picker.Results", Items.Count));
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
