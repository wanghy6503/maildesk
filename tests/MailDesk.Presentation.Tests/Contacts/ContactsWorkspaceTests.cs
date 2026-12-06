using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Contacts;

/// <summary>聯絡人在工作區中的模式：取代清單與閱讀區、與待寄匣互相取代、討論串的作用對象、返回與 Esc，以及資料夾窗格目前所在的項目。</summary>
public sealed class ContactsWorkspaceTests
{
    private static readonly ThreadId First = new(1);
    private static readonly ThreadId Second = new(2);

    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    [Fact]
    public void While_contacts_are_shown_mail_commands_have_no_thread_to_act_on_and_the_selection_waits()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.Click(First);

        _workspace.ShowContacts();

        Assert.True(_workspace.IsContactsShown);
        Assert.True(_workspace.IsListReplaced);
        Assert.Empty(_workspace.TargetThreads);
        Assert.Null(_workspace.TargetThread);
        Assert.Null(_workspace.TargetMessage);
        Assert.Equal([First], _workspace.SelectedThreads);

        _workspace.NavigateTo(_workspace.CurrentView);
        Assert.False(_workspace.IsListReplaced);
        Assert.Equal([First], _workspace.TargetThreads);
    }

    [Fact]
    public void Contacts_and_the_outbox_replace_each_other_and_report_the_change()
    {
        var changed = new List<string?>();
        _workspace.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _workspace.ShowOutbox();
        _workspace.ShowContacts();

        Assert.True(_workspace.IsContactsShown);
        Assert.False(_workspace.IsOutboxShown);
        Assert.Contains(nameof(WorkspaceContext.IsContactsShown), changed);
        Assert.Contains(nameof(WorkspaceContext.IsListReplaced), changed);

        _workspace.ShowOutbox();
        Assert.False(_workspace.IsContactsShown);
        Assert.True(_workspace.IsOutboxShown);
        Assert.True(_workspace.IsListReplaced);
    }

    [Fact]
    public void Going_to_any_view_or_searching_leaves_contacts_without_reloading_the_current_view()
    {
        int viewChanges = 0;
        _workspace.ViewChanged += (_, _) => viewChanges++;
        _workspace.ShowContacts();
        _workspace.NavigateTo(_workspace.CurrentView);
        Assert.False(_workspace.IsContactsShown);
        Assert.Equal(0, viewChanges);

        _workspace.ShowContacts();
        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Drafts));
        Assert.False(_workspace.IsContactsShown);

        _workspace.ShowContacts();
        _workspace.Search("budget");
        Assert.False(_workspace.IsContactsShown);
        Assert.True(_workspace.CurrentView.IsSearch);
    }

    [Fact]
    public void Back_and_escape_leave_the_hidden_list_alone_while_contacts_are_shown()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.Search("agenda");
        _workspace.SetItems([First, Second], []);
        _workspace.SelectAll();
        _workspace.ShowContacts();

        Assert.False(_workspace.GoBack());
        Assert.False(_workspace.Escape());
        Assert.True(_workspace.CurrentView.IsSearch);
        Assert.Equal(2, _workspace.SelectionCount);
    }

    [Fact]
    public void Showing_contacts_closes_a_reading_view_that_took_the_place_of_the_list()
    {
        _workspace.ReadingPanePosition = ReadingPanePosition.Off;
        _workspace.SetItems([First], []);
        _workspace.Click(First);
        Assert.True(_workspace.IsReadingViewOverList);

        _workspace.ShowContacts();

        Assert.False(_workspace.IsReadingViewOverList);
        Assert.Empty(_workspace.BackStack);
    }

    [Fact]
    public void No_folder_pane_item_is_current_while_contacts_are_shown()
    {
        using var folders = new FolderTreeViewModel(new FakeDirectory(), _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        CrossAccountItemViewModel inbox = folders.CrossAccountItems.Single(item => item.Kind == MailboxViewKind.UnifiedInbox);

        _workspace.ShowContacts();
        Assert.All(folders.CrossAccountItems, item => Assert.False(item.IsCurrent));

        folders.Navigate(inbox);
        Assert.True(inbox.IsCurrent);
        Assert.False(_workspace.IsContactsShown);
    }
}
