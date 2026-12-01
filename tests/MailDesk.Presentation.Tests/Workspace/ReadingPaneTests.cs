using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class ReadingPaneTests
{
    [Fact]
    public void The_reading_pane_is_on_the_right_by_default()
    {
        var workspace = new WorkspaceContext(Inbox);

        Assert.Equal(ReadingPanePosition.Right, workspace.ReadingPanePosition);
        Assert.True(workspace.IsReadingPaneVisible);
    }

    [Theory]
    [InlineData(ReadingPanePosition.Right, false, true)]
    [InlineData(ReadingPanePosition.Bottom, false, true)]
    [InlineData(ReadingPanePosition.Off, false, false)]
    [InlineData(ReadingPanePosition.Right, true, false)]
    [InlineData(ReadingPanePosition.Bottom, true, false)]
    public void The_reading_pane_is_visible_only_when_not_off_and_not_in_single_column_layout(
        ReadingPanePosition position,
        bool singleColumn,
        bool visible)
    {
        var workspace = new WorkspaceContext(Inbox)
        {
            ReadingPanePosition = position,
            IsSingleColumnLayout = singleColumn,
        };

        Assert.Equal(visible, workspace.IsReadingPaneVisible);
    }

    [Fact]
    public void The_reading_pane_shows_nothing_one_thread_or_a_batch_depending_on_the_selection()
    {
        WorkspaceContext workspace = Loaded(5);
        Assert.Equal(ReadingTarget.Empty, workspace.ReadingTarget);

        workspace.Click(T(2));
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(2)), workspace.ReadingTarget);

        workspace.Toggle(T(4));
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Batch), workspace.ReadingTarget);

        workspace.Toggle(T(2));
        workspace.Toggle(T(4));
        Assert.Equal(ReadingTarget.Empty, workspace.ReadingTarget);
    }

    [Fact]
    public void Opening_with_a_visible_pane_moves_focus_to_the_reading_region()
    {
        WorkspaceContext workspace = Loaded(5);
        List<FocusTarget> requests = workspace.FollowFocus();
        workspace.Click(T(2));

        workspace.Open();

        Assert.Equal(FocusRegion.Reading, Assert.Single(requests).Region);
        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Opening_with_a_hidden_pane_shows_the_reading_view_over_the_list_and_records_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        List<FocusTarget> requests = workspace.FollowFocus();
        workspace.SelectNext();

        workspace.Open();

        Assert.True(workspace.IsReadingViewOverList);
        Assert.Equal([BackEntryKind.ReadingView], workspace.BackStack);
        Assert.Equal(FocusRegion.Reading, Assert.Single(requests).Region);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Opening_does_nothing_unless_exactly_one_thread_is_selected(int selected)
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        List<FocusTarget> requests = workspace.FollowFocus();
        if (selected == 2)
        {
            workspace.SelectAll();
        }

        workspace.Open();

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
        Assert.Empty(requests);
    }

    [Fact]
    public void Clicking_with_a_hidden_pane_selects_and_then_opens()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.IsSingleColumnLayout = true;

        workspace.Click(T(3));

        Assert.Equal(Ids(3), workspace.SelectedThreads);
        Assert.True(workspace.IsReadingViewOverList);
    }

    [Fact]
    public void Clicking_with_a_visible_pane_only_selects()
    {
        WorkspaceContext workspace = Loaded(5);
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Click(T(3));

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(requests);
    }

    [Fact]
    public void Other_selection_operations_never_open_even_with_a_hidden_pane()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;

        workspace.SelectNext();
        workspace.Toggle(T(3));
        workspace.Toggle(T(3));
        workspace.SelectRange(T(4), addToSelection: false);
        workspace.CollapseSelection();
        workspace.SelectLast();
        workspace.ContextClick(T(1));

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Next_and_previous_conversation_change_the_selection_like_arrow_keys_and_stay_in_the_reading_view()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        workspace.Click(T(2));

        workspace.NextConversation();
        workspace.NextConversation();
        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(4)), workspace.ReadingTarget);

        workspace.PreviousConversation();
        Assert.Equal(Ids(3), workspace.SelectedThreads);
        Assert.True(workspace.IsReadingViewOverList);
        Assert.Equal([BackEntryKind.ReadingView], workspace.BackStack);
    }

    [Fact]
    public void Returning_to_the_list_keeps_selection_lead_and_scroll_position_and_focuses_the_list()
    {
        WorkspaceContext workspace = Loaded(8);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        List<FocusTarget> requests = workspace.FollowFocus();
        workspace.SetScrollAnchor(T(2));
        workspace.Click(T(4));

        Assert.True(workspace.GoBack());

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Lead);
        Assert.Equal(T(2), workspace.ScrollAnchor);
        Assert.Equal(FocusRegion.List, requests[^1].Region);
        Assert.Equal(T(4), workspace.ListFocusItem);
    }

    [Fact]
    public void Showing_the_pane_moves_the_reading_view_into_it_and_drops_its_back_entry()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.IsSingleColumnLayout = true;
        workspace.Click(T(2));
        Assert.True(workspace.IsReadingViewOverList);

        workspace.IsSingleColumnLayout = false;

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.Equal(new ReadingTarget(ReadingTargetKind.Thread, T(2)), workspace.ReadingTarget);
    }

    [Fact]
    public void Changing_the_pane_position_keeps_the_selection()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(1));
        workspace.Toggle(T(3));

        workspace.ReadingPanePosition = ReadingPanePosition.Bottom;
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        workspace.ReadingPanePosition = ReadingPanePosition.Right;

        Assert.Equal(Ids(1, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Lead);
    }

    [Fact]
    public void Switching_views_closes_a_reading_view_over_the_list()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        workspace.Click(T(1));

        workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Only_the_list_or_the_reading_view_occupies_the_list_position()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        Assert.True(workspace.Focus.IsAvailable(FocusRegion.List));
        Assert.False(workspace.Focus.IsAvailable(FocusRegion.Reading));

        workspace.Click(T(1));

        Assert.False(workspace.Focus.IsAvailable(FocusRegion.List));
        Assert.True(workspace.Focus.IsAvailable(FocusRegion.Reading));
    }
}
