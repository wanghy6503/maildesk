using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Folders;

/// <summary>指定用途中的一個選項。</summary>
/// <param name="Role">用途；<see cref="FolderRole.General"/> 是不指定用途。</param>
/// <param name="Name">顯示名稱。</param>
/// <param name="IsCurrent">資料夾目前的用途。</param>
public sealed record FolderRoleChoice(FolderRole Role, string Name, bool IsCurrent)
{
    /// <summary>目前的用途在選項旁的說明；不是目前的用途時是空字串。</summary>
    public string CurrentText => IsCurrent ? FolderManagementStrings.Table["Role.Current"] : string.Empty;
}

/// <summary>
/// 指定用途：為不使用標籤的帳號的資料夾選一個用途（寄件備份、草稿、封存、垃圾郵件、垃圾桶），或取消指定。
/// 只改本機，選了就關閉並以短暫通知說明。原本持有該用途的資料夾改為一般；使用者的決定不被之後的偵測覆蓋。
/// </summary>
/// <remarks>
/// 全程可用鍵盤操作：上下方向鍵移動反白、Enter 選擇、Esc 由覆蓋介面取消；開啟時反白目前的用途。只能在介面執行緒上呼叫。
/// </remarks>
public sealed class FolderRoleViewModel : OverlayViewModel
{
    private static readonly FolderRole[] Roles =
    [
        FolderRole.Sent,
        FolderRole.Drafts,
        FolderRole.Archive,
        FolderRole.Junk,
        FolderRole.Trash,
        FolderRole.General,
    ];

    private readonly IFolderManagement _management;
    private readonly ToastService _toasts;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = FolderManagementStrings.Table;
    private FolderId _collection;
    private string _folderName = string.Empty;
    private FolderRole _current;
    private int _highlighted;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="management">資料夾與標籤管理。</param>
    /// <param name="toasts">完成時的短暫通知。</param>
    /// <param name="onFailure">寫入失敗時呼叫。</param>
    public FolderRoleViewModel(IOverlayPresenter presenter, IFolderManagement management, ToastService toasts, Action<Exception> onFailure)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(onFailure);
        _management = management;
        _toasts = toasts;
        _onFailure = onFailure;
    }

    public string Title => _text["Role.Title"];

    /// <summary>標題下的說明：是哪一個資料夾的用途。</summary>
    public string Prompt => _text.Format("Role.Prompt", _folderName);

    /// <summary>可以選的用途，最後一項是不指定用途。</summary>
    public IReadOnlyList<FolderRoleChoice> Items { get; private set; } = [];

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

    public FolderRoleChoice? Highlighted => Items.Count == 0 ? null : Items[HighlightedIndex];

    /// <summary>最近一次寫入；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>為一個資料夾開啟。</summary>
    /// <param name="collection">資料夾。</param>
    /// <param name="folderName">資料夾的顯示名稱。</param>
    /// <param name="current">目前的用途。</param>
    public void Open(FolderId collection, string folderName, FolderRole current)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        _collection = collection;
        _folderName = folderName;
        _current = current;
        Open();
    }

    /// <summary>上下方向鍵：移動反白，到邊界就停住。</summary>
    public void MoveHighlight(int delta) => HighlightedIndex += delta;

    /// <summary>選擇反白的選項（Enter）。</summary>
    public void ChooseHighlighted()
    {
        if (Highlighted is { } choice)
        {
            Choose(choice);
        }
    }

    /// <summary>選一個用途：與目前相同時只關閉，否則寫入並關閉。</summary>
    public void Choose(FolderRoleChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        Close();
        if (choice.Role != _current)
        {
            CurrentWork = Observe(AssignAsync(choice.Role));
        }
    }

    protected override void Refresh()
    {
        Items = [.. Roles.Select(role => new FolderRoleChoice(role, FolderText.RoleName(role), role == _current))];
        _highlighted = Math.Max(0, Array.IndexOf(Roles, _current));
        OnPropertyChanged(string.Empty);
    }

    private async Task AssignAsync(FolderRole role)
    {
        await _management.AssignRoleAsync(_collection, role, CancellationToken.None);
        _toasts.Show(new Toast(role == FolderRole.General
            ? _text.Format("Done.UnassignRole", _folderName)
            : _text.Format("Done.AssignRole", _folderName, FolderText.RoleName(role))));
    }

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
