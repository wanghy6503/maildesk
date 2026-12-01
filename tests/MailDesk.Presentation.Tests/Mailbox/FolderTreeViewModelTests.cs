using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Mailbox;

public sealed class FolderTreeViewModelTests : IDisposable
{
    private static readonly FolderId InboxId = new(101);
    private static readonly FolderId ProjectsId = new(107);
    private static readonly FolderId WebsiteId = new(108);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeDirectory _directory = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Without_accounts_only_the_cross_account_views_are_shown()
    {
        _directory.Value = Mail.Directory();
        using var tree = new FolderTreeViewModel(_directory, _workspace, new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        Assert.Empty(tree.Accounts);
        Assert.False(tree.HasAccounts);
        Assert.Equal(
            [MailboxViewKind.UnifiedInbox, MailboxViewKind.Starred, MailboxViewKind.Drafts, MailboxViewKind.Sent, MailboxViewKind.AllMail],
            tree.CrossAccountItems.Select(item => item.Kind));
        Assert.Equal(["統一收件匣", "星號", "草稿", "寄件備份", "所有郵件"], tree.CrossAccountItems.Select(item => item.Name));
    }

    [Fact]
    public async Task Accounts_show_their_folder_trees_and_counts()
    {
        _directory.Value = Directory(unread: 3);
        using var tree = new FolderTreeViewModel(_directory, _workspace, new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        AccountNodeViewModel account = Assert.Single(tree.Accounts);
        Assert.Equal("青嶼科技", account.Name);
        Assert.Equal("me@example.com", account.Address);
        Assert.Equal(1, account.IdentityColor);
        Assert.Equal(["收件匣", "專案"], account.Folders.Select(folder => folder.Name));
        FolderNodeViewModel inbox = account.Folders[0];
        Assert.Equal(FolderRole.Inbox, inbox.Role);
        Assert.Equal(3, inbox.UnreadCount);
        Assert.Equal(10, inbox.TotalCount);
        Assert.Equal("官網改版", Assert.Single(account.Folders[1].Children).Name);
        Assert.Equal(5, tree.CrossAccountItems[0].UnreadCount);
    }

    [Fact]
    public async Task The_item_for_the_current_view_is_marked_whatever_the_filter()
    {
        _directory.Value = Directory(unread: 3);
        using var tree = new FolderTreeViewModel(_directory, _workspace, new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        Assert.True(tree.CrossAccountItems[0].IsCurrent);

        FolderNodeViewModel website = tree.Accounts[0].Folders[1].Children[0];
        tree.Navigate(website);
        _workspace.ApplyFilter(ThreadFilter.Unread);

        Assert.Equal(new MailboxView(MailboxViewKind.Folder, Mail.Work, WebsiteId) { Filter = ThreadFilter.Unread }, _workspace.CurrentView);
        Assert.True(website.IsCurrent);
        Assert.False(tree.CrossAccountItems[0].IsCurrent);
        Assert.False(tree.Accounts[0].Folders[0].IsCurrent);
    }

    [Fact]
    public async Task Count_updates_keep_the_nodes_and_their_expansion()
    {
        _directory.Value = Directory(unread: 3);
        using var tree = new FolderTreeViewModel(_directory, _workspace, new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        FolderNodeViewModel projects = tree.Accounts[0].Folders[1];
        projects.IsExpanded = true;
        tree.Accounts[0].IsExpanded = false;
        var folderChanges = 0;
        tree.Accounts[0].Folders.CollectionChanged += (_, _) => folderChanges++;

        _directory.Change(Directory(unread: 7));
        await tree.CurrentLoad;

        Assert.Same(projects, tree.Accounts[0].Folders[1]);
        Assert.True(projects.IsExpanded);
        Assert.False(tree.Accounts[0].IsExpanded);
        Assert.Equal(7, tree.Accounts[0].Folders[0].UnreadCount);
        Assert.Equal(0, folderChanges);
    }

    [Fact]
    public async Task Labels_open_label_views()
    {
        var label = new MailFolder(new FolderId(207), "家庭", FolderRole.General, IsLabel: true, new FolderCounts(0, 2), []);
        _directory.Value = new MailboxDirectory(
            [new AccountFolders(Mail.PersonalAccount, [label])],
            new Dictionary<MailboxViewKind, FolderCounts>());
        using var tree = new FolderTreeViewModel(_directory, _workspace, new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);

        tree.Navigate(tree.Accounts[0].Folders[0]);

        Assert.True(tree.Accounts[0].Folders[0].IsLabel);
        Assert.Equal(new MailboxView(MailboxViewKind.Label, Mail.Personal, new FolderId(207)), _workspace.CurrentView);
    }

    private static MailboxDirectory Directory(int unread) => new(
        [
            new AccountFolders(Mail.WorkAccount,
            [
                new MailFolder(InboxId, "收件匣", FolderRole.Inbox, false, new FolderCounts(unread, 10), []),
                new MailFolder(ProjectsId, "專案", FolderRole.General, false, new FolderCounts(0, 0),
                [
                    new MailFolder(WebsiteId, "官網改版", FolderRole.General, false, new FolderCounts(1, 4), []),
                ]),
            ]),
        ],
        new Dictionary<MailboxViewKind, FolderCounts> { [MailboxViewKind.UnifiedInbox] = new(5, 20) });
}
