using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Status;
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
    private readonly SyncStatusViewModel _status;
    private readonly ISettingsStore _settings;
    private readonly SynchronizationContext _uiContext;
    private readonly Dictionary<AccountId, AccountNodeViewModel> _accountNodes = [];
    private readonly Dictionary<FolderId, FolderNodeViewModel> _folderNodes = [];
    private readonly HashSet<long> _collapsedAccounts;
    private bool _restoringCollapse;

    /// <param name="directory">帳號、資料夾樹與計數的讀取介面。</param>
    /// <param name="workspace">工作脈絡；目前所在的項目取自它。</param>
    /// <param name="status">帳號的同步狀態；每個帳號節點取得自己的狀態。</param>
    /// <param name="settings">設定的讀寫；帳號節點的收合狀態保存在其中。</param>
    /// <param name="uiContext">讀取介面的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    public FolderTreeViewModel(
        IMailboxDirectory directory,
        WorkspaceContext workspace,
        SyncStatusViewModel status,
        ISettingsStore settings,
        SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(uiContext);
        _directory = directory;
        _workspace = workspace;
        _status = status;
        _settings = settings;
        _uiContext = uiContext;
        _collapsedAccounts = [.. settings.Read(FolderPanePreferences.SectionName, new FolderPanePreferences()).CollapsedAccounts];
        CrossAccountItems =
        [
            new CrossAccountItemViewModel(MailboxViewKind.UnifiedInbox, MailboxStrings.Table["NavUnifiedInbox"]),
            new CrossAccountItemViewModel(MailboxViewKind.Starred, MailboxStrings.Table["NavStarred"]),
            new CrossAccountItemViewModel(MailboxViewKind.Drafts, MailboxStrings.Table["NavDrafts"]),
            new CrossAccountItemViewModel(MailboxViewKind.Sent, MailboxStrings.Table["NavSent"]),
            new CrossAccountItemViewModel(MailboxViewKind.AllMail, MailboxStrings.Table["NavAllMail"]),
            new CrossAccountItemViewModel(MailboxViewKind.Snoozed, SnoozeStrings.Table["Nav.Snoozed"]),
            new CrossAccountItemViewModel(MailboxViewKind.Reminders, ReminderStrings.Table["Nav.Reminders"]),
        ];
        _directory.Changed += OnDirectoryChanged;
        _workspace.ViewChanged += OnViewChanged;
        _workspace.PropertyChanged += OnWorkspacePropertyChanged;
        UpdateCurrent();
    }

    /// <summary>跨帳號的檢視；沒有任何帳號時導覽只顯示這些。</summary>
    public IReadOnlyList<CrossAccountItemViewModel> CrossAccountItems { get; }

    public ObservableCollection<AccountNodeViewModel> Accounts { get; } = [];

    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>
    /// 有任何可以收發郵件的帳號（有伺服器的帳號）；只有本機封存時為 <see langword="false"/>。
    /// 新信需要寄件身分，所以啟動路由以它判斷新信要不要等第一個帳號。
    /// </summary>
    public bool HasMailAccounts => Accounts.Any(account => !account.IsLocalArchive);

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
        _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        foreach (AccountNodeViewModel node in _accountNodes.Values)
        {
            node.PropertyChanged -= OnAccountNodeChanged;
        }
    }

    /// <summary>還原保存的收合狀態；還原本身不算使用者的操作，不寫回設定。</summary>
    private void RestoreCollapse(AccountNodeViewModel node)
    {
        _restoringCollapse = true;
        try
        {
            node.IsExpanded = !_collapsedAccounts.Contains(node.Id.Value);
        }
        finally
        {
            _restoringCollapse = false;
        }
    }

    private void OnAccountNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_restoringCollapse || sender is not AccountNodeViewModel node || e.PropertyName != nameof(AccountNodeViewModel.IsExpanded))
        {
            return;
        }

        bool changed = node.IsExpanded ? _collapsedAccounts.Remove(node.Id.Value) : _collapsedAccounts.Add(node.Id.Value);
        if (changed)
        {
            _settings.Write(FolderPanePreferences.SectionName, new FolderPanePreferences { CollapsedAccounts = [.. _collapsedAccounts] });
        }
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => CurrentLoad = LoadAsync(CancellationToken.None), null);

    private void OnViewChanged(object? sender, EventArgs e) => UpdateCurrent();

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceContext.IsListReplaced))
        {
            UpdateCurrent();
        }
    }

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
                // 本機封存沒有伺服器，不顯示同步狀態
                node = new AccountNodeViewModel(entry.Account, entry.Account.IsLocalArchive ? null : _status.For(entry.Account.Id));
                RestoreCollapse(node);
                node.PropertyChanged += OnAccountNodeChanged;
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

        // 已移除的帳號也不再記得它的收合：否則下一次保存會把設定檔清理過的帳號寫回去
        _collapsedAccounts.RemoveWhere(id => !accounts.Exists(node => node.Id.Value == id));
        foreach (AccountId gone in _accountNodes.Keys.Where(id => !accounts.Exists(node => node.Id == id)).ToList())
        {
            _accountNodes[gone].PropertyChanged -= OnAccountNodeChanged;
            _accountNodes.Remove(gone);
        }

        bool hadAccounts = HasAccounts;
        bool hadMailAccounts = HasMailAccounts;
        Sync(Accounts, accounts);
        if (hadAccounts != HasAccounts)
        {
            OnPropertyChanged(nameof(HasAccounts));
        }

        if (hadMailAccounts != HasMailAccounts)
        {
            OnPropertyChanged(nameof(HasMailAccounts));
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

    /// <summary>顯示待寄匣或聯絡人時沒有任何檢視或資料夾是目前所在的項目：它們不是檢視描述，它們自己的導覽項目另外標示。</summary>
    private void UpdateCurrent()
    {
        MailboxView current = _workspace.CurrentView;
        bool replaced = _workspace.IsListReplaced;
        IEnumerable<NavigationItemViewModel> items = CrossAccountItems.Concat<NavigationItemViewModel>(_folderNodes.Values);
        foreach (NavigationItemViewModel item in items)
        {
            item.IsCurrent = !replaced
                && item.View.Kind == current.Kind
                && item.View.Account == current.Account
                && item.View.Folder == current.Folder;
        }
    }
}
