using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Accounts;

public sealed class NewAccountInboxSelectionTests
{
    private static readonly AccountId NewAccount = new(9);
    private static readonly Account NewAccountRecord = new(NewAccount, "someone@example.com", "someone@example.com", 2);
    private static readonly FolderId InboxId = new(901);
    private static readonly FolderId SentId = new(902);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly FakeDirectory _directory = new() { Value = Mail.Directory() };

    private static MailboxDirectory WithNewAccount(params MailFolder[] folders) => new(
        [new AccountFolders(NewAccountRecord, folders)],
        new Dictionary<MailboxViewKind, FolderCounts>());

    private static MailFolder Folder(FolderId id, FolderRole role) => new(id, role.ToString(), role, IsLabel: false, new FolderCounts(0, 0), []);

    [Fact]
    public async Task The_inbox_is_selected_once_the_first_sync_lists_it()
    {
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        using var selection = new NewAccountInboxSelection(tree, _workspace);

        selection.Select(NewAccount);
        _directory.Change(WithNewAccount());
        await tree.CurrentLoad;
        Assert.Equal(MailboxViewKind.UnifiedInbox, _workspace.CurrentView.Kind);

        _directory.Change(WithNewAccount(Folder(SentId, FolderRole.Sent), Folder(InboxId, FolderRole.Inbox)));
        await tree.CurrentLoad;

        Assert.Equal(new MailboxView(MailboxViewKind.Folder, NewAccount, InboxId), _workspace.CurrentView);
    }

    [Fact]
    public async Task An_inbox_that_is_already_listed_is_selected_immediately()
    {
        _directory.Value = WithNewAccount(Folder(InboxId, FolderRole.Inbox));
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        using var selection = new NewAccountInboxSelection(tree, _workspace);

        selection.Select(NewAccount);

        Assert.Equal(InboxId, _workspace.CurrentView.Folder);
    }

    [Fact]
    public async Task Navigating_elsewhere_while_waiting_gives_up_the_selection()
    {
        using var tree = new FolderTreeViewModel(_directory, _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(_cancellationToken);
        using var selection = new NewAccountInboxSelection(tree, _workspace);
        selection.Select(NewAccount);

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        _directory.Change(WithNewAccount(Folder(InboxId, FolderRole.Inbox)));
        await tree.CurrentLoad;

        Assert.Equal(MailboxViewKind.Starred, _workspace.CurrentView.Kind);
    }
}
