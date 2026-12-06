using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class SearchAndBackTests
{
    [Fact]
    public void Searching_shows_results_for_the_current_location_and_records_the_transition()
    {
        WorkspaceContext workspace = Loaded(5, Inbox with { Filter = ThreadFilter.Unread });

        workspace.Search("報價");

        Assert.Equal(Inbox with { Filter = ThreadFilter.Unread, SearchText = "報價" }, workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], workspace.BackStack);
    }

    [Fact]
    public void Searching_again_replaces_the_results_without_another_record()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Search("報價");
        workspace.SetItems(Ids(2), []);

        workspace.Search("合約");

        Assert.Equal("合約", workspace.CurrentView.SearchText);
        Assert.Equal([BackEntryKind.SearchResults], workspace.BackStack);
    }

    [Fact]
    public void Leaving_search_restores_the_previous_view_with_its_selection_scroll_and_focus()
    {
        WorkspaceContext workspace = Loaded(8);
        object row = new();
        workspace.Click(T(3));
        workspace.Toggle(T(5));
        workspace.SetScrollAnchor(T(2));
        workspace.Focus.NotifyFocused(FocusRegion.List, row);
        workspace.Focus.NotifyFocused(FocusRegion.TitleSearch, "search box");
        workspace.Search("invoice");
        workspace.SetItems(Ids(5, 7), []);
        workspace.Focus.NotifyFocused(FocusRegion.List, "result row");
        workspace.Click(T(7));
        List<FocusTarget> requests = workspace.FollowFocus();

        Assert.True(workspace.GoBack());
        workspace.SetItems(Ids(1, 2, 3, 4, 5, 6, 7, 8), []);

        Assert.Equal(Inbox, workspace.CurrentView);
        Assert.Equal(Ids(3, 5), workspace.SelectedThreads);
        Assert.Equal(T(5), workspace.Lead);
        Assert.Equal(T(2), workspace.ScrollAnchor);
        Assert.Equal(new FocusTarget(FocusRegion.List, row), Assert.Single(requests));
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Clearing_the_search_text_leaves_search_results()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Search("invoice");

        workspace.Search("  ");

        Assert.Equal(Inbox, workspace.CurrentView);
        Assert.Empty(workspace.BackStack);
    }

    [Fact]
    public void Switching_folders_is_not_recorded_and_discards_the_search_record()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        Assert.Empty(workspace.BackStack);
        Assert.False(workspace.GoBack());

        workspace.Search("invoice");
        workspace.NavigateTo(new MailboxView(MailboxViewKind.Drafts));

        Assert.Empty(workspace.BackStack);
        Assert.False(workspace.CanGoBack);
    }

    [Fact]
    public void Filtering_search_results_keeps_the_search_record()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Search("invoice");

        workspace.ApplyFilter(ThreadFilter.Starred);

        Assert.True(workspace.CurrentView.IsSearch);
        Assert.Equal([BackEntryKind.SearchResults], workspace.BackStack);
        Assert.True(workspace.GoBack());
        Assert.Equal(Inbox, workspace.CurrentView);
    }

    [Fact]
    public void Back_undoes_the_most_recent_transition_first()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        workspace.Search("invoice");
        workspace.SetItems(Ids(2, 4), []);
        workspace.Click(T(4));
        Assert.Equal([BackEntryKind.SearchResults, BackEntryKind.ReadingView], workspace.BackStack);

        workspace.GoBack();
        Assert.False(workspace.IsReadingViewOverList);
        Assert.True(workspace.CurrentView.IsSearch);

        workspace.GoBack();
        Assert.Equal(Inbox, workspace.CurrentView);
        Assert.False(workspace.GoBack());
    }

    [Fact]
    public void Escape_collapses_a_multiple_selection_before_going_back()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Search("invoice");
        workspace.SetItems(Ids(1, 2, 3), []);
        workspace.SelectAll();

        Assert.True(workspace.Escape());
        Assert.Equal(1, workspace.SelectionCount);
        Assert.True(workspace.CurrentView.IsSearch);

        Assert.True(workspace.Escape());
        Assert.Equal(Inbox, workspace.CurrentView);

        Assert.False(workspace.Escape());
    }

    [Fact]
    public void Escape_returns_from_a_reading_view_over_the_list()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.ReadingPanePosition = ReadingPanePosition.Off;
        workspace.Click(T(2));

        Assert.True(workspace.Escape());

        Assert.False(workspace.IsReadingViewOverList);
        Assert.Equal(Ids(2), workspace.SelectedThreads);
    }
    [Fact]
    public void Searching_in_a_given_scope_records_the_view_it_started_from()
    {
        WorkspaceContext workspace = Loaded(5);
        MailboxView scoped = new MailboxView(MailboxViewKind.AllMail, new AccountId(1)) { SearchText = "報價" };

        workspace.Search(scoped);

        Assert.Equal(scoped, workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], workspace.BackStack);
    }

    [Fact]
    public void Changing_the_scope_or_trash_and_spam_of_search_results_keeps_a_single_record_back_to_the_starting_view()
    {
        WorkspaceContext workspace = Loaded(8);
        workspace.Click(T(4));
        workspace.SetScrollAnchor(T(3));
        workspace.Search("報價");
        workspace.SetItems(Ids(2, 4), []);

        workspace.Search(new MailboxView(MailboxViewKind.AllMail) { SearchText = "報價" });
        workspace.Search(workspace.CurrentView with { SearchIncludesTrashAndSpam = true });
        workspace.Search(workspace.CurrentView with { SearchText = "合約" });

        Assert.Equal([BackEntryKind.SearchResults], workspace.BackStack);
        Assert.True(workspace.GoBack());
        workspace.SetItems(Ids(1, 2, 3, 4, 5, 6, 7, 8), []);
        Assert.Equal(Inbox, workspace.CurrentView);
        Assert.Equal(Ids(4), workspace.SelectedThreads);
        Assert.Equal(T(3), workspace.ScrollAnchor);
        Assert.False(workspace.CanGoBack);
    }

    [Fact]
    public void Searching_with_a_view_that_is_not_a_search_is_rejected()
    {
        WorkspaceContext workspace = Loaded(3);

        Assert.Throws<ArgumentException>(() => workspace.Search(new MailboxView(MailboxViewKind.AllMail)));
        Assert.Equal(Inbox, workspace.CurrentView);
    }

    [Fact]
    public void Searching_the_same_view_again_changes_nothing()
    {
        WorkspaceContext workspace = Loaded(3);
        workspace.Search("報價");
        int switches = 0;
        workspace.ViewChanged += (_, _) => switches++;

        workspace.Search(workspace.CurrentView);

        Assert.Equal(0, switches);
    }
}
