using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Shell;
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
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        Assert.Empty(tree.Accounts);
        Assert.False(tree.HasAccounts);
        Assert.Equal(
            [MailboxViewKind.UnifiedInbox, MailboxViewKind.Starred, MailboxViewKind.Drafts, MailboxViewKind.Sent, MailboxViewKind.AllMail, MailboxViewKind.Snoozed, MailboxViewKind.Reminders],
            tree.CrossAccountItems.Select(item => item.Kind));
        Assert.Equal(["統一收件匣", "星號", "草稿", "寄件備份", "所有郵件", "稍後處理", "提醒"], tree.CrossAccountItems.Select(item => item.Name));
    }

    [Fact]
    public async Task Accounts_show_their_folder_trees_and_counts()
    {
        _directory.Value = Directory(unread: 3);
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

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
        // 清單容器的輔助節點以字串表示為名稱
        Assert.Equal("青嶼科技", account.ToString());
        Assert.Equal("收件匣", inbox.ToString());
        Assert.Equal("統一收件匣", tree.CrossAccountItems[0].ToString());
    }

    [Fact]
    public async Task The_item_for_the_current_view_is_marked_whatever_the_filter()
    {
        _directory.Value = Directory(unread: 3);
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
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
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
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
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);

        tree.Navigate(tree.Accounts[0].Folders[0]);

        Assert.True(tree.Accounts[0].Folders[0].IsLabel);
        Assert.Equal(new MailboxView(MailboxViewKind.Label, Mail.Personal, new FolderId(207)), _workspace.CurrentView);
    }

    [Fact]
    public async Task Folders_with_a_role_show_the_localized_role_name_instead_of_the_server_name()
    {
        _directory.Value = ServerNamedDirectory();
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        Assert.Equal(
            ["收件匣", "草稿", "寄件備份", "封存", "垃圾郵件", "垃圾桶", "Receipts"],
            tree.Accounts[0].Folders.Select(folder => folder.Name));
    }

    [Fact]
    public async Task Role_names_follow_the_interface_language()
    {
        using CultureScope english = CultureScope.English();
        _directory.Value = ServerNamedDirectory();
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        Assert.Equal(
            ["Inbox", "Drafts", "Sent", "Archive", "Junk", "Trash", "Receipts"],
            tree.Accounts[0].Folders.Select(folder => folder.Name));
    }

    [Fact]
    public async Task A_folder_that_gains_a_role_switches_to_the_role_name_and_back()
    {
        var general = new MailFolder(new FolderId(301), "Posteingang", FolderRole.General, false, default, []);
        _directory.Value = new MailboxDirectory([new AccountFolders(Mail.WorkAccount, [general])], new Dictionary<MailboxViewKind, FolderCounts>());
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        FolderNodeViewModel node = tree.Accounts[0].Folders[0];
        Assert.Equal("Posteingang", node.Name);

        _directory.Change(new MailboxDirectory([new AccountFolders(Mail.WorkAccount, [general with { Role = FolderRole.Inbox }])], new Dictionary<MailboxViewKind, FolderCounts>()));
        await tree.CurrentLoad;
        Assert.Same(node, tree.Accounts[0].Folders[0]);
        Assert.Equal("收件匣", node.Name);

        _directory.Change(new MailboxDirectory([new AccountFolders(Mail.WorkAccount, [general])], new Dictionary<MailboxViewKind, FolderCounts>()));
        await tree.CurrentLoad;
        Assert.Equal("Posteingang", node.Name);
    }

    [Fact]
    public async Task An_account_without_a_display_name_shows_its_address()
    {
        var unnamed = new Account(Mail.Work, string.Empty, "me@example.com", 1);
        _directory.Value = Mail.Directory(unnamed);
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        Assert.Equal("me@example.com", tree.Accounts[0].Name);
    }

    [Fact]
    public async Task The_account_node_follows_the_sync_status_through_every_state()
    {
        using CultureScope chinese = CultureScope.Chinese();
        var sync = new FakeMailSyncService();
        using SyncStatusViewModel status = Mail.Sync(sync);
        _directory.Value = Directory(unread: 0);
        using var tree = new FolderTreeViewModel(_directory, _workspace, status, new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        AccountStatusViewModel node = tree.Accounts[0].Status!;

        sync.Publish(Mail.Work, AccountSyncState.Connecting);
        Assert.Equal(AccountStatusIcon.Syncing, node.Icon);

        sync.Publish(Mail.Work, AccountSyncState.NeedsAttention, new MailError(MailErrorReason.CertificateUntrusted));
        Assert.Equal(AccountStatusIcon.NeedsAttention, node.Icon);
        Assert.Equal("伺服器的憑證不受信任，請檢視後決定是否繼續。", node.Message);
        Assert.Equal([AccountAction.ViewCertificate], node.Actions.Select(item => item.Action));

        sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));
        Assert.Equal(AccountStatusIcon.Offline, node.Icon);
        Assert.Equal([AccountAction.Retry], node.Actions.Select(item => item.Action));

        sync.Publish(Mail.Work, AccountSyncState.Synced);
        Assert.False(node.HasIcon);
        Assert.Equal([AccountAction.SyncNow], node.Actions.Select(item => item.Action));
    }

    [Fact]
    public async Task Collapsing_an_account_is_saved_and_restored_when_the_pane_is_built_again()
    {
        var settings = new InMemorySettingsStore();
        _directory.Value = Directory(unread: 0);
        using (var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), settings, new InlineSynchronizationContext()))
        {
            await tree.ActivateAsync(_cancellationToken);
            Assert.True(tree.Accounts[0].IsExpanded);

            tree.Accounts[0].IsExpanded = false;
        }

        using var restored = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), settings, new InlineSynchronizationContext());
        await restored.ActivateAsync(_cancellationToken);

        Assert.False(restored.Accounts[0].IsExpanded);
        Assert.Equal(1, settings.Writes[FolderPanePreferences.SectionName]);
    }

    [Fact]
    public async Task Rebuilding_the_pane_does_not_save_the_collapse_state_again()
    {
        var settings = new InMemorySettingsStore();
        _directory.Value = Directory(unread: 0);
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), settings, new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);

        _directory.Change(Directory(unread: 3));
        await tree.CurrentLoad;

        Assert.False(settings.Writes.ContainsKey(FolderPanePreferences.SectionName));
    }

    [Fact]
    public async Task A_removed_account_is_forgotten_so_the_next_save_does_not_write_its_collapse_state_back()
    {
        var settings = new InMemorySettingsStore();
        settings.Write(FolderPanePreferences.SectionName, new FolderPanePreferences { CollapsedAccounts = [Mail.Personal.Value, 99] });
        _directory.Value = Mail.Directory(Mail.WorkAccount, Mail.PersonalAccount);
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), settings, new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);

        // 個人信箱被移除，設定檔中它的收合狀態已由清理移除
        _directory.Change(Mail.Directory(Mail.WorkAccount));
        await tree.CurrentLoad;
        settings.Write(FolderPanePreferences.SectionName, new FolderPanePreferences());
        tree.Accounts[0].IsExpanded = false;

        Assert.Equal([Mail.Work.Value], settings.Read(FolderPanePreferences.SectionName, new FolderPanePreferences()).CollapsedAccounts);
    }

    /// <summary>伺服器以自己的語言命名有角色的資料夾，例如 Gmail 的所有郵件在讀取契約中以封存呈現。</summary>
    private static MailboxDirectory ServerNamedDirectory() => new(
        [
            new AccountFolders(Mail.WorkAccount,
            [
                new MailFolder(new FolderId(301), "INBOX", FolderRole.Inbox, false, default, []),
                new MailFolder(new FolderId(302), "[Gmail]/Drafts", FolderRole.Drafts, true, default, []),
                new MailFolder(new FolderId(303), "Gesendete Objekte", FolderRole.Sent, false, default, []),
                new MailFolder(new FolderId(304), "All Mail", FolderRole.Archive, false, default, []),
                new MailFolder(new FolderId(305), "Spam", FolderRole.Junk, false, default, []),
                new MailFolder(new FolderId(306), "Deleted Items", FolderRole.Trash, false, default, []),
                new MailFolder(new FolderId(307), "Receipts", FolderRole.General, true, default, []),
            ]),
        ],
        new Dictionary<MailboxViewKind, FolderCounts>());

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
