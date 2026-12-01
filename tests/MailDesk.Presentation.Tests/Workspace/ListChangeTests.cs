using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class ListChangeTests
{
    [Fact]
    public void Additions_updates_and_reordering_keep_selection_anchor_lead_and_scroll_anchor()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));
        workspace.ExtendNext();
        workspace.MoveLeadNext();
        workspace.SetScrollAnchor(T(2));
        int notifications = 0;
        workspace.SelectionChanged += (_, _) => notifications++;

        workspace.SetItems(Ids(50, 51, 1, 2, 3, 4, 5, 6), []);
        workspace.SetItems(Ids(50, 51, 1, 2, 3, 4, 5, 6), []);
        workspace.SetItems(Ids(6, 50, 4, 51, 3, 1, 2, 5), []);

        Assert.Equal(0, notifications);
        Assert.Equal(new HashSet<ThreadId>(Ids(2, 3)), [.. workspace.SelectedThreads]);
        Assert.Equal(T(2), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
        Assert.Equal(T(2), workspace.ScrollAnchor);
    }

    [Fact]
    public void Local_removal_of_some_selected_items_keeps_the_rest_selected()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));
        workspace.Toggle(T(4));
        workspace.Toggle(T(5));

        workspace.Remove(RemovalReason.LocalAction, 4);

        Assert.Equal(Ids(2, 5), workspace.SelectedThreads);
    }

    [Fact]
    public void Local_removal_of_the_only_selected_item_advances_to_the_next_item()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        workspace.Remove(RemovalReason.LocalAction, 3);

        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Local_removal_of_a_multiple_selection_advances_past_the_first_removed_item()
    {
        WorkspaceContext workspace = Loaded(8);
        workspace.Click(T(2));
        workspace.Toggle(T(3));
        workspace.Toggle(T(6));

        workspace.Remove(RemovalReason.LocalAction, 2, 3, 6);

        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Local_removal_of_the_last_item_selects_the_one_before_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(5));

        workspace.Remove(RemovalReason.LocalAction, 5);

        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Local_removal_of_the_trailing_items_selects_the_last_remaining_item()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(4));
        workspace.ExtendNext();
        workspace.ExtendNext();

        workspace.Remove(RemovalReason.LocalAction, 4, 5, 6);

        Assert.Equal(Ids(3), workspace.SelectedThreads);
    }

    [Fact]
    public void Local_removal_that_empties_the_list_leaves_no_selection()
    {
        WorkspaceContext workspace = Loaded(2);
        workspace.SelectAll();

        workspace.Remove(RemovalReason.LocalAction, 1, 2);

        Assert.Empty(workspace.SelectedThreads);
        Assert.Null(workspace.Anchor);
        Assert.Null(workspace.Lead);
        Assert.Equal(ReadingTargetKind.None, workspace.ReadingTarget.Kind);
    }

    [Fact]
    public void Other_source_removal_drops_the_item_without_selecting_another()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        workspace.Remove(RemovalReason.OtherSource, 3);

        Assert.Empty(workspace.SelectedThreads);
    }

    [Fact]
    public void Other_source_removal_moves_the_lead_to_the_next_item_and_the_anchor_to_the_lead()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(1));
        workspace.Toggle(T(3));

        workspace.Remove(RemovalReason.OtherSource, 3);

        Assert.Equal(Ids(1), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Lead);
        Assert.Equal(T(4), workspace.Anchor);
    }

    [Fact]
    public void Other_source_removal_of_the_last_item_moves_the_lead_back()
    {
        WorkspaceContext workspace = Loaded(4);
        workspace.Click(T(2));
        workspace.MoveLeadNext();
        workspace.MoveLeadNext();

        workspace.Remove(RemovalReason.OtherSource, 4);

        Assert.Equal(T(3), workspace.Lead);
        Assert.Equal(T(2), workspace.Anchor);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }

    [Fact]
    public void Other_source_removal_of_the_displayed_thread_keeps_it_in_the_reading_pane_until_the_selection_changes()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        workspace.Remove(RemovalReason.OtherSource, 3);
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Retained, T(3)), workspace.ReadingTarget);

        workspace.SetItems(Ids(0, 1, 2, 4, 5), []);
        workspace.MoveLeadNext();
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Retained, T(3)), workspace.ReadingTarget);

        workspace.Click(T(1));
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(1)), workspace.ReadingTarget);
    }

    [Fact]
    public void Other_source_removal_of_one_of_several_selected_threads_is_not_retained()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        workspace.Toggle(T(3));

        workspace.Remove(RemovalReason.OtherSource, 3);

        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(2)), workspace.ReadingTarget);
    }

    [Fact]
    public void Local_removal_of_the_displayed_thread_shows_the_next_one_instead_of_retaining_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        workspace.Remove(RemovalReason.LocalAction, 3);

        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(4)), workspace.ReadingTarget);
    }

    [Fact]
    public void Removing_the_scroll_anchor_moves_it_to_the_next_item()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.SetScrollAnchor(T(2));

        workspace.Remove(RemovalReason.OtherSource, 2);

        Assert.Equal(T(3), workspace.ScrollAnchor);
    }

    [Fact]
    public void List_changes_never_move_the_keyboard_focus()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Focus.NotifyFocused(FocusRegion.Navigation, "tree");
        workspace.Click(T(3));
        var requests = new List<FocusTarget>();
        workspace.Focus.FocusRequested += (_, target) => requests.Add(target);

        workspace.SetItems(Ids(9, 1, 2, 3, 4, 5, 6), []);
        workspace.Remove(RemovalReason.LocalAction, 3);
        workspace.Remove(RemovalReason.OtherSource, 4);

        Assert.Empty(requests);
        Assert.Equal(FocusRegion.Navigation, workspace.Focus.Current);
    }

    [Fact]
    public void A_removal_without_a_stated_reason_is_treated_as_another_source()
    {
        WorkspaceContext workspace = Loaded(4);
        workspace.Click(T(2));

        workspace.SetItems(Ids(1, 3, 4), []);

        Assert.Empty(workspace.SelectedThreads);
        Assert.Equal(ReadingTargetKind.Retained, workspace.ReadingTarget.Kind);
    }
}
