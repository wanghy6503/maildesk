using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Mailbox;

/// <summary>導覽中可以前往的項目：跨帳號的檢視、資料夾或標籤。</summary>
public abstract class NavigationItemViewModel : ObservableObject
{
    private string _name;
    private FolderCounts _counts;
    private bool _isCurrent;

    private protected NavigationItemViewModel(MailboxView view, string name)
    {
        View = view;
        _name = name;
    }

    /// <summary>前往這個項目時切換到的檢視（篩選為全部、不是搜尋結果）。</summary>
    public MailboxView View { get; }

    public string Name
    {
        get => _name;
        internal set => SetProperty(ref _name, value);
    }

    public int UnreadCount => _counts.Unread;

    public int TotalCount => _counts.Total;

    /// <summary>
    /// 項目旁顯示的數量：一般是未讀的討論串數；「稍後處理」與「提醒」是它們的討論串數（其中的郵件不一定未讀，
    /// 數量說明有幾個在等待喚回或回覆）。為零時不顯示。
    /// </summary>
    public int BadgeCount => View.Kind is MailboxViewKind.Snoozed or MailboxViewKind.Reminders ? _counts.Total : _counts.Unread;

    /// <summary>目前所在的項目：目前檢視的位置就是這個項目（不論篩選與搜尋）。</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }

    /// <summary>
    /// 清單容器為每個資料項目建立的輔助節點以這個字串為名稱；沒有覆寫時是型別名稱，螢幕報讀器會念出它。
    /// </summary>
    public override string ToString() => Name;

    internal void SetCounts(FolderCounts counts)
    {
        if (_counts != counts)
        {
            _counts = counts;
            OnPropertyChanged(nameof(UnreadCount));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(BadgeCount));
        }
    }
}

/// <summary>跨帳號的檢視：統一收件匣、星號、草稿、寄件備份、所有郵件、稍後處理、提醒。</summary>
public sealed class CrossAccountItemViewModel : NavigationItemViewModel
{
    internal CrossAccountItemViewModel(MailboxViewKind kind, string name)
        : base(new MailboxView(kind), name)
    {
    }

    public MailboxViewKind Kind => View.Kind;
}

/// <summary>帳號的資料夾或標籤。</summary>
public sealed class FolderNodeViewModel : NavigationItemViewModel
{
    private bool _isExpanded;
    private FolderRole _role;

    internal FolderNodeViewModel(AccountId account, MailFolder folder, int level)
        : base(new MailboxView(folder.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, account, folder.Id), DisplayName(folder))
    {
        Id = folder.Id;
        _role = folder.Role;
        Level = level;
    }

    public FolderId Id { get; }

    /// <summary>在資料夾樹中的深度，最上層是 0；導覽項目以它決定縮排。</summary>
    public int Level { get; }

    public FolderRole Role
    {
        get => _role;
        internal set => SetProperty(ref _role, value);
    }

    public bool IsLabel => View.Kind == MailboxViewKind.Label;

    public ObservableCollection<FolderNodeViewModel> Children { get; } = [];

    /// <summary>子資料夾是否展開；資料重新整理時保留。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>
    /// 有角色的項目以角色的在地化名稱顯示，不使用伺服器上的名稱：各家伺服器對同一個角色的命名不同，
    /// 也不隨介面語言改變。一般的資料夾與標籤顯示自己的名稱。
    /// </summary>
    internal static string DisplayName(MailFolder folder) => folder.Role switch
    {
        FolderRole.Inbox => MailboxStrings.Table["FolderInbox"],
        FolderRole.Drafts => MailboxStrings.Table["FolderDrafts"],
        FolderRole.Sent => MailboxStrings.Table["FolderSent"],
        FolderRole.Archive => MailboxStrings.Table["FolderArchive"],
        FolderRole.Junk => MailboxStrings.Table["FolderJunk"],
        FolderRole.Trash => MailboxStrings.Table["FolderTrash"],
        _ => folder.Name,
    };
}

/// <summary>一個帳號與它的資料夾樹。</summary>
public sealed class AccountNodeViewModel : ObservableObject
{
    private Account _account;
    private bool _isExpanded = true;

    internal AccountNodeViewModel(Account account, AccountStatusViewModel? status)
    {
        _account = account;
        Status = status;
    }

    public AccountId Id => _account.Id;

    /// <summary>顯示名稱；帳號沒有名稱時顯示位址，節點不會變成空白。</summary>
    public string Name => string.IsNullOrWhiteSpace(_account.Name) ? _account.Address : _account.Name;

    public string Address => _account.Address;

    /// <summary>帳號是本機封存：沒有位址與同步狀態，右鍵選單提供匯入 EML。</summary>
    public bool IsLocalArchive => _account.IsLocalArchive;

    /// <summary>同步狀態；沒有帳號與同步的模式中為 <see langword="null"/>。</summary>
    public AccountStatusViewModel? Status { get; }

    /// <summary>識別色的索引，1 到 8。</summary>
    public int IdentityColor => _account.IdentityColor;

    public ObservableCollection<FolderNodeViewModel> Folders { get; } = [];

    /// <summary>資料夾樹是否展開；預設展開，資料重新整理時保留。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>清單容器為每個資料項目建立的輔助節點以這個字串為名稱。</summary>
    public override string ToString() => Name;

    internal void SetAccount(Account account)
    {
        if (_account != account)
        {
            _account = account;
            OnPropertyChanged(string.Empty);
        }
    }
}
