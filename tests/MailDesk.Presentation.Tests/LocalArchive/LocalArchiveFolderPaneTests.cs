using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.LocalArchive;

/// <summary>
/// 資料夾窗格中的本機封存：和其他帳號一樣列出名稱與資料夾，但沒有同步狀態（不會顯示連線中或錯誤）；
/// 只有本機封存時仍然算有帳號（郵件操作可用），但不算有可以寄信的帳號。
/// </summary>
public sealed class LocalArchiveFolderPaneTests
{
    private static readonly Account Archive = new(new AccountId(9), "本機封存", string.Empty, 2) { IsLocalArchive = true };

    [Fact]
    public async Task The_archive_is_listed_with_its_folders_and_without_a_sync_status()
    {
        var directory = new FakeDirectory
        {
            Value = new MailboxDirectory(
                [
                    new AccountFolders(Mail.WorkAccount, []),
                    new AccountFolders(Archive, [new MailFolder(new FolderId(91), "匯入", FolderRole.General, false, new FolderCounts(0, 2), [])]),
                ],
                new Dictionary<MailboxViewKind, FolderCounts>()),
        };
        var sync = new FakeMailSyncService();
        sync.Publish(new AccountSyncStatus { Account = Mail.Work, State = AccountSyncState.Synced });
        using var tree = new FolderTreeViewModel(directory, new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), Mail.Sync(sync), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(TestContext.Current.CancellationToken);

        AccountNodeViewModel archive = tree.Accounts[1];
        Assert.True(archive.IsLocalArchive);
        Assert.Equal("本機封存", archive.Name);
        Assert.Null(archive.Status);
        Assert.Equal(["匯入"], archive.Folders.Select(folder => folder.Name));
        Assert.NotNull(tree.Accounts[0].Status);
        Assert.False(tree.Accounts[0].IsLocalArchive);
    }

    [Fact]
    public async Task Only_an_archive_counts_as_having_accounts_but_not_mail_accounts()
    {
        var directory = new FakeDirectory { Value = new MailboxDirectory([new AccountFolders(Archive, [])], new Dictionary<MailboxViewKind, FolderCounts>()) };
        using var tree = new FolderTreeViewModel(directory, new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        var changed = new List<string?>();
        tree.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await tree.ActivateAsync(TestContext.Current.CancellationToken);
        Assert.True(tree.HasAccounts);
        Assert.False(tree.HasMailAccounts);

        directory.Change(new MailboxDirectory([new AccountFolders(Archive, []), new AccountFolders(Mail.WorkAccount, [])], new Dictionary<MailboxViewKind, FolderCounts>()));
        await tree.CurrentLoad;

        Assert.True(tree.HasMailAccounts);
        Assert.Contains(nameof(FolderTreeViewModel.HasMailAccounts), changed);
    }
}
