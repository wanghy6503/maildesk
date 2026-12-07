using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tray;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Tray;

/// <summary>
/// 系統匣與工作列的未讀數就是資料夾窗格中統一收件匣的未讀數：兩處永遠一致，不另外查詢郵件資料庫。
/// </summary>
public sealed class InboxUnreadCountTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly FakeDirectory _directory = new();

    [Fact]
    public async Task The_count_is_the_unread_number_of_the_unified_inbox()
    {
        _directory.Value = Directory(unread: 6);
        using FolderTreeViewModel tree = Tree();
        using var count = new FolderTreeInboxUnreadCount(tree);
        int changes = 0;
        count.Changed += (_, _) => changes++;

        await tree.ActivateAsync(_cancellationToken);

        Assert.Equal(6, count.Unread);
        Assert.Equal(tree.CrossAccountItems[0].UnreadCount, count.Unread);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task A_new_count_is_reported_once_it_reaches_the_folder_pane()
    {
        _directory.Value = Directory(unread: 2);
        using FolderTreeViewModel tree = Tree();
        await tree.ActivateAsync(_cancellationToken);
        using var count = new FolderTreeInboxUnreadCount(tree);
        int changes = 0;
        count.Changed += (_, _) => changes++;

        _directory.Change(Directory(unread: 0));

        Assert.Equal(0, count.Unread);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task The_disposed_count_no_longer_reports_changes()
    {
        _directory.Value = Directory(unread: 2);
        using FolderTreeViewModel tree = Tree();
        await tree.ActivateAsync(_cancellationToken);
        var count = new FolderTreeInboxUnreadCount(tree);
        int changes = 0;
        count.Changed += (_, _) => changes++;
        count.Dispose();

        _directory.Change(Directory(unread: 9));

        Assert.Equal(0, changes);
    }

    private FolderTreeViewModel Tree() => new(
        _directory,
        new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)),
        Mail.NoSync(),
        new InMemorySettingsStore(),
        new InlineSynchronizationContext());

    private static MailboxDirectory Directory(int unread) => new(
        [new AccountFolders(Mail.WorkAccount, [new MailFolder(new FolderId(101), "收件匣", FolderRole.Inbox, false, new FolderCounts(unread, 10), [])])],
        new Dictionary<MailboxViewKind, FolderCounts> { [MailboxViewKind.UnifiedInbox] = new(unread, 10) });
}
