using System.Collections.Specialized;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Accounts;

/// <summary>
/// 新增帳號之後選取它的收件匣。帳號剛加入時資料夾窗格可能還沒有它，收件匣要等初次同步列出資料夾後才出現，
/// 所以先記下要選取的帳號，等資料夾窗格出現該帳號的收件匣時才切換過去。
/// </summary>
/// <remarks>
/// 等待期間使用者自己切換到其他檢視時放棄，不把使用者拉回新帳號。只能在介面執行緒上使用。
/// </remarks>
public sealed class NewAccountInboxSelection : IDisposable
{
    private readonly FolderTreeViewModel _folders;
    private readonly WorkspaceContext _workspace;
    private AccountId? _pending;
    private AccountNodeViewModel? _watched;
    private bool _navigating;

    public NewAccountInboxSelection(FolderTreeViewModel folders, WorkspaceContext workspace)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(workspace);
        _folders = folders;
        _workspace = workspace;
        _folders.Accounts.CollectionChanged += OnTreeChanged;
        _workspace.ViewChanged += OnViewChanged;
    }

    /// <summary>選取 <paramref name="account"/> 的收件匣：已經出現就立即切換，否則等它出現。取代先前等待中的帳號。</summary>
    public void Select(AccountId account)
    {
        _pending = account;
        TrySelect();
    }

    public void Dispose()
    {
        Watch(null);
        _folders.Accounts.CollectionChanged -= OnTreeChanged;
        _workspace.ViewChanged -= OnViewChanged;
    }

    private static FolderNodeViewModel? FindInbox(IEnumerable<FolderNodeViewModel> folders)
    {
        foreach (FolderNodeViewModel folder in folders)
        {
            if (folder.Role == FolderRole.Inbox && !folder.IsLabel)
            {
                return folder;
            }

            if (FindInbox(folder.Children) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private void OnTreeChanged(object? sender, NotifyCollectionChangedEventArgs e) => TrySelect();

    private void OnViewChanged(object? sender, EventArgs e)
    {
        if (!_navigating)
        {
            _pending = null;
            Watch(null);
        }
    }

    private void TrySelect()
    {
        if (_pending is not { } account)
        {
            return;
        }

        AccountNodeViewModel? node = _folders.Accounts.FirstOrDefault(candidate => candidate.Id == account);
        Watch(node);
        if (node is null || FindInbox(node.Folders) is not { } inbox)
        {
            return;
        }

        _pending = null;
        Watch(null);
        _navigating = true;
        try
        {
            _folders.Navigate(inbox);
        }
        finally
        {
            _navigating = false;
        }
    }

    // 資料夾窗格重新讀取時，帳號節點沿用而它的資料夾集合被重新填入，所以要監看那個帳號的資料夾集合
    private void Watch(AccountNodeViewModel? node)
    {
        if (ReferenceEquals(node, _watched))
        {
            return;
        }

        if (_watched is not null)
        {
            _watched.Folders.CollectionChanged -= OnTreeChanged;
        }

        _watched = node;
        if (node is not null)
        {
            node.Folders.CollectionChanged += OnTreeChanged;
        }
    }
}
