using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Outbox;

/// <summary>待寄匣在工作區中的顯示：取代清單與閱讀區、討論串的作用對象、資料夾窗格目前所在的項目，以及需要處理的前往。</summary>
public sealed class OutboxWorkspaceTests
{
    private static readonly ThreadId First = new(1);
    private static readonly ThreadId Second = new(2);

    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    [Fact]
    public void While_the_outbox_is_shown_mail_commands_have_no_thread_to_act_on()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.Click(First);
        Assert.Equal([First], _workspace.TargetThreads);

        _workspace.ShowOutbox();

        Assert.Empty(_workspace.TargetThreads);
        Assert.Null(_workspace.TargetThread);
        Assert.Null(_workspace.TargetMessage);

        // 清單的選取保留，回到清單時作用對象恢復
        Assert.Equal([First], _workspace.SelectedThreads);
        _workspace.NavigateTo(_workspace.CurrentView);
        Assert.Equal([First], _workspace.TargetThreads);
    }

    [Fact]
    public void Going_to_the_current_view_again_leaves_the_outbox_without_reloading_the_list()
    {
        int viewChanges = 0;
        _workspace.ViewChanged += (_, _) => viewChanges++;
        _workspace.ShowOutbox();

        _workspace.NavigateTo(_workspace.CurrentView);

        Assert.False(_workspace.IsOutboxShown);
        Assert.Equal(0, viewChanges);
    }

    [Fact]
    public void Going_to_another_view_or_searching_leaves_the_outbox()
    {
        _workspace.ShowOutbox();
        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        Assert.False(_workspace.IsOutboxShown);

        _workspace.ShowOutbox();
        _workspace.Search("agenda");
        Assert.False(_workspace.IsOutboxShown);
        Assert.True(_workspace.CurrentView.IsSearch);
    }

    [Fact]
    public void Back_and_escape_do_nothing_to_the_hidden_list_while_the_outbox_is_shown()
    {
        _workspace.SetItems([First, Second], []);
        _workspace.Search("agenda");
        _workspace.SetItems([First, Second], []);
        _workspace.SelectAll();
        _workspace.ShowOutbox();

        Assert.False(_workspace.GoBack());
        Assert.False(_workspace.Escape());
        Assert.True(_workspace.CurrentView.IsSearch);
        Assert.Equal(2, _workspace.SelectionCount);
    }

    [Fact]
    public void Showing_the_outbox_closes_a_reading_view_that_took_the_place_of_the_list()
    {
        _workspace.ReadingPanePosition = ReadingPanePosition.Off;
        _workspace.SetItems([First], []);
        _workspace.Click(First);
        Assert.True(_workspace.IsReadingViewOverList);

        _workspace.ShowOutbox();

        Assert.False(_workspace.IsReadingViewOverList);
        Assert.Empty(_workspace.BackStack);
        Assert.True(_workspace.Focus.IsAvailable(FocusRegion.List));
    }

    [Fact]
    public void No_folder_pane_item_is_current_while_the_outbox_is_shown()
    {
        using var folders = new FolderTreeViewModel(new FakeDirectory(), _workspace, Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        CrossAccountItemViewModel inbox = folders.CrossAccountItems.Single(item => item.Kind == MailboxViewKind.UnifiedInbox);
        Assert.True(inbox.IsCurrent);

        _workspace.ShowOutbox();
        Assert.All(folders.CrossAccountItems, item => Assert.False(item.IsCurrent));

        folders.Navigate(inbox);
        Assert.True(inbox.IsCurrent);
    }

    [Fact]
    public void Showing_the_oldest_attention_item_runs_its_link()
    {
        var attention = new AttentionService();
        var shown = new List<string>();
        attention.Add("outbox", "submission:1", () => shown.Add("1"));
        attention.Add("outbox", "submission:2", () => shown.Add("2"));

        Assert.True(attention.ShowOldest());
        Assert.Equal(["1"], shown);

        attention.Remove("outbox", "submission:1");
        Assert.True(attention.ShowOldest());
        Assert.Equal(["1", "2"], shown);
    }

    [Fact]
    public void An_oldest_attention_item_without_a_link_is_left_to_the_caller()
    {
        var attention = new AttentionService();
        Assert.False(attention.ShowOldest());

        attention.Add("operations", "operations.batch.7");
        attention.Add("outbox", "submission:1", () => throw new InvalidOperationException("The newer item must not be shown."));

        Assert.False(attention.ShowOldest());
    }

    [Fact]
    public void A_link_from_any_source_of_the_item_is_used_and_leaves_with_that_source()
    {
        var attention = new AttentionService();
        int shown = 0;
        attention.Add("sending", "submission:1");
        attention.Add("outbox", "submission:1", () => shown++);

        Assert.True(attention.ShowOldest());
        Assert.Equal(1, shown);
        Assert.Equal(1, attention.Count);

        attention.Remove("outbox", "submission:1");
        Assert.Equal(1, attention.Count);
        Assert.False(attention.ShowOldest());
    }
}
