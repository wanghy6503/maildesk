using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Mailbox;

/// <summary>
/// 資料夾窗格：上方是跨帳號的檢視，下方是各帳號的資料夾樹與計數。
/// 資料改變時重用既有的節點，展開狀態不會因為計數更新而遺失。
/// </summary>
/// <remarks>
/// 讀取介面的通知經由建構時指定的同步內容轉到介面執行緒；其他成員都必須在介面執行緒上呼叫。
/// </remarks>
public sealed class FolderTreeViewModel : ObservableObject, IDisposable
{
    private readonly IMailboxDirectory _directory;
    private readonly WorkspaceContext _workspace;
    private readonly SynchronizationContext _uiContext;
    private readonly Dictionary<AccountId, AccountNodeViewModel> _accountNodes = [];
    private readonly Dictionary<FolderId, FolderNodeViewModel> _folderNodes = [];

    public FolderTreeViewModel(IMailboxDirectory directory, WorkspaceContext workspace, SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(uiContext);
        _directory = directory;
        _workspace = workspace;
        _uiContext = uiContext;
        CrossAccountItems =
        [
            new CrossAccountItemViewModel(MailboxViewKind.UnifiedInbox, MailboxStrings.Table["NavUnifiedInbox"]),
            new CrossAccountItemViewModel(MailboxViewKind.Starred, MailboxStrings.Table["NavStarred"]),
            new CrossAccountItemViewModel(MailboxViewKind.Drafts, MailboxStrings.Table["NavDrafts"]),
            new CrossAccountItemViewModel(MailboxViewKind.Sent, MailboxStrings.Table["NavSent"]),
            new CrossAccountItemViewModel(MailboxViewKind.AllMail, MailboxStrings.Table["NavAllMail"]),
        ];
        _directory.Changed += OnDirectoryChanged;
        _workspace.ViewChanged += OnViewChanged;
        UpdateCurrent();
    }

    /// <summary>跨帳號的檢視；沒有任何帳號時導覽只顯示這些。</summary>
    public IReadOnlyList<CrossAccountItemViewModel> CrossAccountItems { get; }

    public ObservableCollection<AccountNodeViewModel> Accounts { get; } = [];

    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>讀取帳號、資料夾樹與計數；之後內容改變時自動更新。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        CurrentLoad = LoadAsync(cancellationToken);
        return CurrentLoad;
    }

    /// <summary>前往一個項目：切換到它的檢視。</summary>
    public void Navigate(NavigationItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _workspace.NavigateTo(item.View);
    }

    public void Dispose()
    {
        _directory.Changed -= OnDirectoryChanged;
        _workspace.ViewChanged -= OnViewChanged;
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => CurrentLoad = LoadAsync(CancellationToken.None), null);

    private void OnViewChanged(object? sender, EventArgs e) => UpdateCurrent();

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        foreach (CrossAccountItemViewModel item in CrossAccountItems)
        {
            item.SetCounts(directory.CrossAccountCounts.GetValueOrDefault(item.Kind));
        }

        var accounts = new List<AccountNodeViewModel>();
        var seen = new HashSet<FolderId>();
        foreach (AccountFolders entry in directory.Accounts)
        {
            if (!_accountNodes.TryGetValue(entry.Account.Id, out AccountNodeViewModel? node))
            {
                node = new AccountNodeViewModel(entry.Account);
                _accountNodes[entry.Account.Id] = node;
            }

            node.SetAccount(entry.Account);
            Sync(node.Folders, Nodes(entry.Account.Id, entry.Folders, seen, level: 0));
            accounts.Add(node);
        }

        // 已不存在的帳號與資料夾不再保留節點
        foreach (FolderId gone in _folderNodes.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _folderNodes.Remove(gone);
        }

        foreach (AccountId gone in _accountNodes.Keys.Where(id => !accounts.Exists(node => node.Id == id)).ToList())
        {
            _accountNodes.Remove(gone);
        }

        bool hadAccounts = HasAccounts;
        Sync(Accounts, accounts);
        if (hadAccounts != HasAccounts)
        {
            OnPropertyChanged(nameof(HasAccounts));
        }

        UpdateCurrent();
    }

    private List<FolderNodeViewModel> Nodes(AccountId account, IReadOnlyList<MailFolder> folders, HashSet<FolderId> seen, int level)
    {
        var nodes = new List<FolderNodeViewModel>(folders.Count);
        foreach (MailFolder folder in folders)
        {
            if (!_folderNodes.TryGetValue(folder.Id, out FolderNodeViewModel? node))
            {
                node = new FolderNodeViewModel(account, folder, level);
                _folderNodes[folder.Id] = node;
            }

            seen.Add(folder.Id);
            node.Name = FolderNodeViewModel.DisplayName(folder);
            node.Role = folder.Role;
            node.SetCounts(folder.Counts);
            Sync(node.Children, Nodes(account, folder.Children, seen, level + 1));
            nodes.Add(node);
        }

        return nodes;
    }

    // 結構沒有改變時不動集合；資料夾新增、刪除或改變順序時才重新排列（節點本身沿用）
    private static void Sync<T>(ObservableCollection<T> target, List<T> desired)
    {
        if (target.SequenceEqual(desired))
        {
            return;
        }

        target.Clear();
        foreach (T item in desired)
        {
            target.Add(item);
        }
    }

    private void UpdateCurrent()
    {
        MailboxView current = _workspace.CurrentView;
        IEnumerable<NavigationItemViewModel> items = CrossAccountItems.Concat<NavigationItemViewModel>(_folderNodes.Values);
        foreach (NavigationItemViewModel item in items)
        {
            item.IsCurrent = item.View.Kind == current.Kind
                && item.View.Account == current.Account
                && item.View.Folder == current.Folder;
        }
    }
}
