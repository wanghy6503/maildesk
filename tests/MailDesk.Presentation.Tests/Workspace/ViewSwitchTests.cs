using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class ViewSwitchTests
{
    private static readonly MailboxView Starred = new(MailboxViewKind.Starred);

    [Fact]
    public void Switching_views_saves_selection_anchor_lead_and_scroll_anchor_and_restores_them_on_return()
    {
        WorkspaceContext workspace = Loaded(10);
        workspace.Click(T(3));
        workspace.ExtendNext();
        workspace.MoveLeadNext();
        workspace.SetScrollAnchor(T(2));

        workspace.NavigateTo(Starred);
        Assert.Empty(workspace.SelectedThreads);
        Assert.Empty(workspace.Items);
        workspace.SetItems(Ids(20, 21), []);
        workspace.Click(T(21));

        workspace.NavigateTo(Inbox);
        workspace.SetItems(Ids(1, 2, 3, 4, 5, 6, 7, 8, 9, 10), []);

        Assert.Equal(Ids(3, 4), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(5), workspace.Lead);
        Assert.Equal(T(2), workspace.ScrollAnchor);
    }

    [Fact]
    public void Restoring_drops_items_that_no_longer_exist()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));
        workspace.Toggle(T(4));
        workspace.SetScrollAnchor(T(4));

        workspace.NavigateTo(Starred);
        workspace.SetItems(Ids(20), []);
        workspace.NavigateTo(Inbox);
        workspace.SetItems(Ids(1, 2, 3, 5, 6), []);

        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.Null(workspace.Lead);
        Assert.Null(workspace.Anchor);
        Assert.Null(workspace.ScrollAnchor);
    }

    [Fact]
    public void Returning_to_a_view_asks_for_at_least_as_many_items_as_were_loaded()
    {
        WorkspaceContext workspace = Loaded(180);
        workspace.Click(T(170));

        workspace.NavigateTo(Starred);
        Assert.Equal(0, workspace.RestoredLoadedCount);
        workspace.SetItems(Ids(1), []);

        workspace.NavigateTo(Inbox);
        Assert.Equal(180, workspace.RestoredLoadedCount);
    }

    [Fact]
    public void Leaving_a_view_before_it_loaded_keeps_the_state_saved_earlier()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(4));
        workspace.NavigateTo(Starred);
        workspace.SetItems(Ids(20), []);

        workspace.NavigateTo(Inbox);
        workspace.NavigateTo(Starred);
        workspace.NavigateTo(Inbox);
        workspace.SetItems(Ids(1, 2, 3, 4, 5), []);

        Assert.Equal(Ids(4), workspace.SelectedThreads);
    }

    [Fact]
    public void A_view_that_was_never_visited_starts_without_selection()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(1));

        workspace.NavigateTo(Starred);
        workspace.SetItems(Ids(1, 2, 3), []);

        Assert.Empty(workspace.SelectedThreads);
        Assert.Null(workspace.Lead);
    }

    [Fact]
    public void View_state_lives_only_in_memory()
    {
        WorkspaceContext first = Loaded(5);
        first.Click(T(2));
        first.NavigateTo(Starred);

        WorkspaceContext second = Loaded(5);

        Assert.Empty(second.SelectedThreads);
        Assert.Equal(0, second.RestoredLoadedCount);
    }

    [Fact]
    public void Navigating_to_the_current_view_does_nothing()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        int changes = 0;
        workspace.ViewChanged += (_, _) => changes++;

        workspace.NavigateTo(new MailboxView(MailboxViewKind.UnifiedInbox));

        Assert.Equal(0, changes);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }

    [Fact]
    public void A_filter_is_a_different_view_of_the_same_location_with_its_own_state()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));

        workspace.ApplyFilter(ThreadFilter.Unread);
        Assert.Equal(Inbox with { Filter = ThreadFilter.Unread }, workspace.CurrentView);
        workspace.SetItems(Ids(2, 4), []);
        Assert.Empty(workspace.SelectedThreads);
        workspace.Click(T(4));

        workspace.ApplyFilter(ThreadFilter.All);
        workspace.SetItems(Ids(1, 2, 3, 4, 5), []);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }

    [Fact]
    public void Switching_views_announces_the_view_after_the_selection_is_cleared()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        int selectionWhenAnnounced = -1;
        workspace.ViewChanged += (_, _) => selectionWhenAnnounced = workspace.SelectionCount;

        workspace.NavigateTo(Starred);

        Assert.Equal(0, selectionWhenAnnounced);
        Assert.Equal(ReadingTarget.Empty, workspace.ReadingTarget);
    }

    [Fact]
    public void Switching_views_clears_a_retained_thread()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));
        workspace.Remove(RemovalReason.OtherSource, 3);

        workspace.NavigateTo(Starred);

        Assert.Equal(ReadingTarget.Empty, workspace.ReadingTarget);
    }
}
