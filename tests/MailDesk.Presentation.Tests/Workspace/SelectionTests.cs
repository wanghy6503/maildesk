using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class SelectionTests
{
    [Fact]
    public void Click_selects_only_that_item_and_makes_it_anchor_and_lead()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Toggle(T(1));
        workspace.Toggle(T(2));

        workspace.Click(T(4));

        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Toggle_adds_an_item_that_is_not_selected_and_removes_one_that_is()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(1));

        workspace.Toggle(T(3));
        Assert.Equal(Ids(1, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(3), workspace.Lead);

        workspace.Toggle(T(1));
        Assert.Equal(Ids(3), workspace.SelectedThreads);
        Assert.Equal(T(1), workspace.Anchor);
        Assert.Equal(T(1), workspace.Lead);
    }

    [Fact]
    public void Shift_click_selects_the_range_from_the_anchor_and_keeps_the_anchor()
    {
        WorkspaceContext workspace = Loaded(8);
        workspace.Click(T(3));

        workspace.SelectRange(T(6), addToSelection: false);
        Assert.Equal(Ids(3, 4, 5, 6), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(6), workspace.Lead);

        workspace.SelectRange(T(1), addToSelection: false);
        Assert.Equal(Ids(1, 2, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(1), workspace.Lead);
    }

    [Fact]
    public void Shift_click_without_an_anchor_starts_the_range_at_the_first_item()
    {
        WorkspaceContext workspace = Loaded(6);

        workspace.SelectRange(T(3), addToSelection: false);

        Assert.Equal(Ids(1, 2, 3), workspace.SelectedThreads);
        Assert.Equal(T(1), workspace.Anchor);
        Assert.Equal(T(3), workspace.Lead);
    }

    [Fact]
    public void Ctrl_shift_click_adds_the_range_to_the_existing_selection()
    {
        WorkspaceContext workspace = Loaded(10);
        workspace.Click(T(1));
        workspace.Toggle(T(5));

        workspace.SelectRange(T(7), addToSelection: true);

        Assert.Equal(Ids(1, 5, 6, 7), workspace.SelectedThreads);
        Assert.Equal(T(5), workspace.Anchor);
        Assert.Equal(T(7), workspace.Lead);
    }

    [Fact]
    public void Arrow_keys_select_the_adjacent_item()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        workspace.Toggle(T(4));

        workspace.SelectNext();
        Assert.Equal(Ids(5), workspace.SelectedThreads);
        Assert.Equal(T(5), workspace.Anchor);
        Assert.Equal(T(5), workspace.Lead);

        workspace.SelectPrevious();
        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Arrow_keys_without_a_lead_select_the_first_going_down_and_the_last_going_up()
    {
        WorkspaceContext down = Loaded(5);
        WorkspaceContext up = Loaded(5);

        down.SelectNext();
        up.SelectPrevious();

        Assert.Equal(Ids(1), down.SelectedThreads);
        Assert.Equal(Ids(5), up.SelectedThreads);
    }

    [Fact]
    public void Arrow_keys_at_the_edge_change_nothing()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.Click(T(1));
        workspace.Toggle(T(3));
        int notifications = 0;
        workspace.SelectionChanged += (_, _) => notifications++;

        workspace.SelectNext();

        Assert.Equal(Ids(1, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Lead);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void Shift_arrow_moves_the_lead_and_selects_from_the_anchor_to_the_lead()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(3));

        workspace.ExtendNext();
        workspace.ExtendNext();
        Assert.Equal(Ids(3, 4, 5), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(5), workspace.Lead);

        workspace.ExtendPrevious();
        workspace.ExtendPrevious();
        workspace.ExtendPrevious();
        Assert.Equal(Ids(2, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(2), workspace.Lead);
    }

    [Fact]
    public void Ctrl_arrow_moves_only_the_lead()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));

        workspace.MoveLeadNext();
        workspace.MoveLeadNext();

        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.Equal(T(2), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);

        workspace.MoveLeadPrevious();
        Assert.Equal(T(3), workspace.Lead);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }

    [Fact]
    public void Ctrl_space_toggles_the_lead_and_makes_it_the_anchor()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));
        workspace.MoveLeadNext();
        workspace.MoveLeadNext();

        workspace.ToggleLead();
        Assert.Equal(Ids(2, 4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);

        workspace.ToggleLead();
        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Anchor);
        Assert.Equal(T(4), workspace.Lead);
    }

    [Fact]
    public void Home_end_and_paging_select_the_target_like_an_arrow_key()
    {
        WorkspaceContext workspace = Loaded(20);
        workspace.Click(T(5));

        workspace.SelectLast();
        Assert.Equal(Ids(20), workspace.SelectedThreads);

        workspace.SelectFirst();
        Assert.Equal(Ids(1), workspace.SelectedThreads);
        Assert.Equal(T(1), workspace.Anchor);

        workspace.PageDown(pageSize: 7);
        Assert.Equal(Ids(8), workspace.SelectedThreads);

        workspace.PageDown(pageSize: 7);
        workspace.PageDown(pageSize: 7);
        Assert.Equal(Ids(20), workspace.SelectedThreads);

        workspace.PageUp(pageSize: 7);
        Assert.Equal(Ids(13), workspace.SelectedThreads);
        Assert.Equal(T(13), workspace.Lead);
    }

    [Fact]
    public void Home_end_and_paging_with_shift_extend_from_the_anchor()
    {
        WorkspaceContext workspace = Loaded(20);
        workspace.Click(T(5));

        workspace.PageDown(pageSize: 4, extend: true);
        Assert.Equal(Ids(5, 6, 7, 8, 9), workspace.SelectedThreads);
        Assert.Equal(T(5), workspace.Anchor);
        Assert.Equal(T(9), workspace.Lead);

        workspace.SelectFirst(extend: true);
        Assert.Equal(Ids(1, 2, 3, 4, 5), workspace.SelectedThreads);

        workspace.SelectLast(extend: true);
        Assert.Equal(16, workspace.SelectionCount);
        Assert.Equal(T(5), workspace.Anchor);
        Assert.Equal(T(20), workspace.Lead);
    }

    [Fact]
    public void Select_all_selects_every_loaded_item_with_the_first_as_anchor_and_keeps_the_lead()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        workspace.SelectAll();

        Assert.Equal(Ids(1, 2, 3, 4, 5), workspace.SelectedThreads);
        Assert.Equal(T(1), workspace.Anchor);
        Assert.Equal(T(3), workspace.Lead);
        Assert.True(workspace.IsSelectAllSelection);
    }

    [Fact]
    public void Select_all_without_a_lead_makes_the_first_item_the_lead()
    {
        WorkspaceContext workspace = Loaded(5);

        workspace.SelectAll();

        Assert.Equal(T(1), workspace.Lead);
    }

    [Fact]
    public void Select_all_covers_only_the_loaded_items_and_any_other_operation_ends_its_scope()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.SelectAll();

        workspace.SetItems(Ids(1, 2, 3, 4, 5), []);
        Assert.Equal(Ids(1, 2, 3), workspace.SelectedThreads);
        Assert.True(workspace.IsSelectAllSelection);

        workspace.Toggle(T(5));
        Assert.False(workspace.IsSelectAllSelection);
    }

    [Fact]
    public void Collapse_keeps_only_the_lead()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(2));
        workspace.ExtendNext();
        workspace.ExtendNext();

        workspace.CollapseSelection();

        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(4), workspace.Lead);

        // 錨點跟著前導項目：接下來的範圍選取由收合後的項目開始，而不是由收合前的起點
        Assert.Equal(T(4), workspace.Anchor);
        workspace.ExtendNext();
        Assert.Equal(Ids(4, 5), workspace.SelectedThreads);
    }

    [Fact]
    public void Collapse_without_a_lead_clears_the_selection()
    {
        // 回到檢視時前導項目已不存在，但其他選取的項目還在
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        workspace.Toggle(T(3));
        workspace.NavigateTo(new Core.Mailbox.MailboxView(Core.Mailbox.MailboxViewKind.Starred));
        workspace.SetItems(Ids(9), []);
        workspace.NavigateTo(Inbox);
        workspace.SetItems(Ids(1, 2, 4, 5), []);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.Null(workspace.Lead);

        workspace.CollapseSelection();

        Assert.Empty(workspace.SelectedThreads);
    }

    [Fact]
    public void Right_click_keeps_the_selection_when_the_item_is_selected()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(1));
        workspace.Toggle(T(3));

        workspace.ContextClick(T(3));
        Assert.Equal(Ids(1, 3), workspace.SelectedThreads);

        workspace.ContextClick(T(5));
        Assert.Equal(Ids(5), workspace.SelectedThreads);
        Assert.Equal(T(5), workspace.Anchor);
        Assert.Equal(T(5), workspace.Lead);
    }

    [Fact]
    public void Right_click_never_opens_the_thread()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;

        workspace.ContextClick(T(2));

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Selecting_only_one_item_replaces_a_multiple_selection_that_already_contains_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(1));
        workspace.Toggle(T(3));
        workspace.Toggle(T(4));

        workspace.SelectOnly(T(3));

        Assert.Equal(Ids(3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Anchor);
        Assert.Equal(T(3), workspace.Lead);
    }

    [Fact]
    public void Selecting_only_one_item_never_opens_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;

        workspace.SelectOnly(T(2));

        Assert.Equal(Ids(2), workspace.SelectedThreads);
        Assert.False(workspace.IsReadingViewOverList);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Dragging_a_selected_item_drags_the_whole_selection_and_otherwise_only_that_item()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(4));
        workspace.Toggle(T(2));

        Assert.Equal(Ids(2, 4), workspace.GetDragItems(T(4)));
        Assert.Equal(Ids(5), workspace.GetDragItems(T(5)));
        Assert.Equal(Ids(2, 4), workspace.SelectedThreads);
    }

    [Fact]
    public void Selection_is_reported_in_list_order_not_in_the_order_it_was_made()
    {
        WorkspaceContext workspace = Loaded(6);
        workspace.Click(T(5));
        workspace.Toggle(T(1));
        workspace.Toggle(T(3));

        Assert.Equal(Ids(1, 3, 5), workspace.SelectedThreads);

        workspace.SetItems(Ids(5, 4, 3, 2, 1, 6), []);
        Assert.Equal(Ids(5, 3, 1), workspace.SelectedThreads);
    }

    [Fact]
    public void Selection_follows_identifiers_when_items_are_inserted_before_it()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(2));
        workspace.Toggle(T(3));

        workspace.SetItems(Ids(100, 101, 1, 2, 3, 4, 5), []);

        Assert.Equal(Ids(2, 3), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.Lead);
        Assert.Equal(T(3), workspace.Anchor);
    }

    [Fact]
    public void Operations_on_items_that_are_not_loaded_change_nothing()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.Click(T(2));

        workspace.Click(T(99));
        workspace.Toggle(T(99));
        workspace.SelectRange(T(99), addToSelection: false);

        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }

    [Fact]
    public void Keyboard_operations_on_an_empty_list_change_nothing()
    {
        var workspace = new WorkspaceContext(Inbox);
        workspace.SetItems([], []);

        workspace.SelectNext();
        workspace.ExtendPrevious();
        workspace.MoveLeadNext();
        workspace.ToggleLead();
        workspace.SelectFirst();
        workspace.PageDown(10);
        workspace.SelectAll();

        Assert.Empty(workspace.SelectedThreads);
        Assert.Null(workspace.Lead);
        Assert.Null(workspace.Anchor);
    }
}
