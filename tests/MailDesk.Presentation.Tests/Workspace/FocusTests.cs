using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class FocusTests
{
    [Fact]
    public void The_workspace_has_seven_regions_in_cycle_order()
    {
        Assert.Equal(
            [
                FocusRegion.TitleSearch,
                FocusRegion.CommandBar,
                FocusRegion.Navigation,
                FocusRegion.List,
                FocusRegion.Reading,
                FocusRegion.Assistant,
                FocusRegion.StatusBar,
            ],
            Enum.GetValues<FocusRegion>());
    }

    [Fact]
    public void Initial_focus_is_in_the_list()
    {
        var workspace = new WorkspaceContext(Inbox);

        Assert.Equal(FocusRegion.List, workspace.Focus.Current);
        Assert.Equal(FocusRegion.List, workspace.Focus.LastContentRegion);
    }

    [Fact]
    public void Next_and_previous_region_cycle_in_order_and_skip_unavailable_regions()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.Focus.SetAvailable(FocusRegion.Assistant, true);
        List<FocusTarget> requests = workspace.FollowFocus();

        for (int i = 0; i < 7; i++)
        {
            workspace.Focus.MoveNext();
        }

        Assert.Equal(
            [
                FocusRegion.Reading,
                FocusRegion.Assistant,
                FocusRegion.StatusBar,
                FocusRegion.TitleSearch,
                FocusRegion.CommandBar,
                FocusRegion.Navigation,
                FocusRegion.List,
            ],
            requests.Select(r => r.Region));

        requests.Clear();
        workspace.Focus.SetAvailable(FocusRegion.Assistant, false);
        workspace.Focus.SetAvailable(FocusRegion.CommandBar, false);
        workspace.Focus.MovePrevious();
        workspace.Focus.MovePrevious();
        workspace.Focus.MovePrevious();
        Assert.Equal([FocusRegion.Navigation, FocusRegion.TitleSearch, FocusRegion.StatusBar], requests.Select(r => r.Region));
    }

    [Fact]
    public void The_assistant_is_skipped_until_the_shell_opens_it()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.MoveNext();

        Assert.Equal(FocusRegion.StatusBar, Assert.Single(requests).Region);
    }

    [Fact]
    public void A_hidden_reading_pane_is_skipped()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.MoveNext();

        Assert.Equal(FocusRegion.StatusBar, Assert.Single(requests).Region);
    }

    [Fact]
    public void Each_region_returns_to_the_element_that_last_had_focus()
    {
        WorkspaceContext workspace = Loaded(3);
        object filterChip = new();
        object folder = new();
        workspace.Focus.NotifyFocused(FocusRegion.List, filterChip);
        workspace.Focus.NotifyFocused(FocusRegion.Navigation, folder);
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.MoveNext();
        workspace.Focus.MoveTo(FocusRegion.Navigation);

        Assert.Equal(new FocusTarget(FocusRegion.List, filterChip), requests[0]);
        Assert.Equal(new FocusTarget(FocusRegion.Navigation, folder), requests[1]);
    }

    [Fact]
    public void A_region_without_a_remembered_element_uses_its_default_and_the_list_default_is_the_lead_or_the_first_item()
    {
        WorkspaceContext workspace = Loaded(4);
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.MoveTo(FocusRegion.Reading);
        Assert.Null(requests[0].Element);
        Assert.Equal(T(1), workspace.ListFocusItem);

        workspace.Click(T(3));
        workspace.MoveLeadNext();
        Assert.Equal(T(4), workspace.ListFocusItem);
    }

    [Fact]
    public void Only_content_regions_change_the_last_content_region()
    {
        WorkspaceContext workspace = Loaded(3);

        workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        workspace.Focus.NotifyFocused(FocusRegion.TitleSearch, null);
        workspace.Focus.NotifyFocused(FocusRegion.CommandBar, null);
        workspace.Focus.NotifyFocused(FocusRegion.StatusBar, null);

        Assert.Equal(FocusRegion.StatusBar, workspace.Focus.Current);
        Assert.Equal(FocusRegion.Reading, workspace.Focus.LastContentRegion);

        workspace.Focus.NotifyFocused(FocusRegion.Navigation, null);
        Assert.Equal(FocusRegion.Navigation, workspace.Focus.LastContentRegion);
        workspace.Focus.NotifyFocused(FocusRegion.Assistant, null);
        Assert.Equal(FocusRegion.Assistant, workspace.Focus.LastContentRegion);
    }

    [Fact]
    public void Leaving_an_empty_search_box_returns_to_the_last_content_region()
    {
        WorkspaceContext workspace = Loaded(3);
        object row = new();
        workspace.Focus.NotifyFocused(FocusRegion.List, row);
        workspace.Focus.NotifyFocused(FocusRegion.TitleSearch, "search box");
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.MoveToLastContentRegion();

        Assert.Equal(new FocusTarget(FocusRegion.List, row), Assert.Single(requests));
    }

    [Fact]
    public void Closing_an_overlay_returns_focus_to_where_it_was_before()
    {
        WorkspaceContext workspace = Loaded(3);
        object button = new();
        workspace.Focus.NotifyFocused(FocusRegion.CommandBar, button);
        FocusTarget before = workspace.Focus.Capture();
        workspace.Focus.NotifyFocused(FocusRegion.CommandBar, "another button");
        List<FocusTarget> requests = workspace.FollowFocus();

        workspace.Focus.Restore(before);

        Assert.Equal(new FocusTarget(FocusRegion.CommandBar, button), Assert.Single(requests));
    }

    [Fact]
    public void Moving_to_an_unavailable_region_does_nothing()
    {
        WorkspaceContext workspace = Loaded(3);
        List<FocusTarget> requests = workspace.FollowFocus();

        Assert.False(workspace.Focus.MoveTo(FocusRegion.Assistant));
        Assert.Empty(requests);
    }

    [Fact]
    public void Selection_and_view_changes_do_not_move_focus()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Focus.NotifyFocused(FocusRegion.CommandBar, null);
        var requests = new List<FocusTarget>();
        workspace.Focus.FocusRequested += (_, target) => requests.Add(target);

        workspace.Click(T(2));
        workspace.SelectAll();
        workspace.NavigateTo(new Core.Mailbox.MailboxView(Core.Mailbox.MailboxViewKind.Drafts));
        workspace.SetItems(Ids(7, 8), []);

        Assert.Empty(requests);
        Assert.Equal(FocusRegion.CommandBar, workspace.Focus.Current);
    }
}
