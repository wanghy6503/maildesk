using System.Collections.Specialized;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Mailbox;

public sealed class ThreadListViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakeMailSyncService _sync = new();
    private readonly SyncStatusViewModel _status;

    public ThreadListViewModelTests() => _status = Mail.Sync(_sync);

    public void Dispose()
    {
        _status.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Activation_loads_the_first_page_in_list_order_and_hands_the_items_to_the_workspace()
    {
        _source.Data = _ => Mail.Threads(30);
        using ThreadListViewModel list = Create(pageSize: 10);

        await list.ActivateAsync(_cancellationToken);

        Assert.Equal(Ids(1, 2, 3, 4, 5, 6, 7, 8, 9, 10), list.Rows.Select(row => row.Id));
        Assert.Equal(list.Rows.Select(row => row.Id), _workspace.Items);
        Assert.True(list.HasMore);
        Assert.False(list.IsLoading);
        Assert.Null(list.EmptyKind);
    }

    [Fact]
    public async Task Loading_more_appends_the_next_page_until_there_is_nothing_more()
    {
        _source.Data = _ => Mail.Threads(25);
        using ThreadListViewModel list = Create(pageSize: 10);
        await list.ActivateAsync(_cancellationToken);
        ThreadRowViewModel first = list.Rows[0];

        await list.LoadMoreAsync(_cancellationToken);
        await list.LoadMoreAsync(_cancellationToken);
        await list.LoadMoreAsync(_cancellationToken);

        Assert.Equal(25, list.Rows.Count);
        Assert.Same(first, list.Rows[0]);
        Assert.False(list.HasMore);
        Assert.Equal(25, _workspace.Items.Count);
        Assert.Equal([10, 10, 10], _source.Last.Requests);
    }

    [Fact]
    public async Task Returning_to_a_view_loads_at_least_as_many_items_as_before_so_the_selection_survives()
    {
        _source.Data = _ => Mail.Threads(40);
        using ThreadListViewModel list = Create(pageSize: 10);
        await list.ActivateAsync(_cancellationToken);
        await list.LoadMoreAsync(_cancellationToken);
        await list.LoadMoreAsync(_cancellationToken);
        _workspace.Click(T(27));

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        await list.CurrentLoad;
        _workspace.NavigateTo(Inbox);
        await list.CurrentLoad;

        Assert.Equal([30], _source.Last.Requests);
        Assert.Equal(Ids(27), _workspace.SelectedThreads);
        Assert.True(list.Rows.Single(row => row.Id == T(27)).IsSelected);
    }

    [Fact]
    public async Task Rows_show_whether_they_are_selected_and_which_one_is_the_lead()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = await Activated();

        _workspace.Click(T(2));
        _workspace.Toggle(T(4));
        _workspace.MoveLeadNext();

        Assert.Equal([false, true, false, true, false], list.Rows.Select(row => row.IsSelected));
        Assert.Equal([false, false, false, false, true], list.Rows.Select(row => row.IsLead));
    }

    [Fact]
    public async Task Changes_are_applied_incrementally_without_rebuilding_the_collection()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = await Activated();
        ThreadRowViewModel third = list.Rows[2];
        var actions = new List<NotifyCollectionChangedAction>();
        list.Rows.CollectionChanged += (_, e) => actions.Add(e.Action);
        var rowChanges = new List<string?>();
        third.PropertyChanged += (_, e) => rowChanges.Add(e.PropertyName);

        _source.Last.Emit(Ids(0, 1, 2, 3, 4, 5), added: [Mail.Thread(0, FixedTimeProvider.Thursday)]);
        _source.Last.Emit(Ids(0, 1, 2, 3, 4, 5), updated: [Mail.Thread(3, unread: true)]);
        _source.Last.Emit(Ids(0, 1, 2, 3, 5), removed: [new ThreadRemoval(T(4), RemovalReason.OtherSource)]);
        _source.Last.Emit(Ids(5, 0, 1, 2, 3));

        Assert.Equal(
            [NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Move],
            actions);
        Assert.Equal(Ids(5, 0, 1, 2, 3), list.Rows.Select(row => row.Id));
        Assert.Same(third, list.Rows.Single(row => row.Id == T(3)));
        Assert.True(third.IsUnread);
        Assert.Contains(string.Empty, rowChanges);
        Assert.Equal(list.Rows.Select(row => row.Id), _workspace.Items);
    }

    [Fact]
    public async Task Background_additions_updates_reordering_and_other_source_removals_keep_the_selection_and_the_lead()
    {
        _source.Data = _ => Mail.Threads(6);
        using ThreadListViewModel list = await Activated();
        _workspace.Click(T(2));
        _workspace.ExtendNext();
        _workspace.MoveLeadNext();

        _source.Last.Emit(Ids(0, 1, 2, 3, 4, 5, 6), added: [Mail.Thread(0, FixedTimeProvider.Thursday)]);
        _source.Last.Emit(Ids(0, 1, 2, 3, 4, 5, 6), updated: [Mail.Thread(2, starred: true)]);
        _source.Last.Emit(Ids(6, 0, 1, 2, 3, 4, 5));
        _source.Last.Emit(Ids(6, 0, 2, 3, 4, 5), removed: [new ThreadRemoval(T(1), RemovalReason.OtherSource)]);

        Assert.Equal(Ids(2, 3), _workspace.SelectedThreads);
        Assert.Equal(T(4), _workspace.Lead);
        Assert.Equal(T(2), _workspace.Anchor);
        Assert.True(list.Rows.Single(row => row.Id == T(2)).IsSelected);
        Assert.True(list.Rows.Single(row => row.Id == T(4)).IsLead);
    }

    [Fact]
    public async Task Other_source_removal_of_the_selected_thread_selects_nothing_else()
    {
        _source.Data = _ => Mail.Threads(4);
        using ThreadListViewModel list = await Activated();
        _workspace.Click(T(2));

        _source.Last.Emit(Ids(1, 3, 4), removed: [new ThreadRemoval(T(2), RemovalReason.OtherSource)]);

        Assert.Empty(_workspace.SelectedThreads);
        Assert.DoesNotContain(list.Rows, row => row.IsSelected);
        Assert.Equal(ReadingTargetKind.Retained, _workspace.ReadingTarget.Kind);
    }

    [Fact]
    public async Task Local_removal_of_a_single_selection_advances_to_the_next_row()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = await Activated();
        _workspace.Click(T(2));

        _source.Last.Emit(Ids(1, 3, 4, 5), removed: [new ThreadRemoval(T(2), RemovalReason.LocalAction)]);

        Assert.Equal(Ids(3), _workspace.SelectedThreads);
        Assert.True(list.Rows.Single(row => row.Id == T(3)).IsSelected);
        Assert.True(list.Rows.Single(row => row.Id == T(3)).IsLead);
    }

    [Fact]
    public async Task Local_removal_of_a_multiple_selection_advances_past_the_first_removed_row()
    {
        _source.Data = _ => Mail.Threads(6);
        using ThreadListViewModel list = await Activated();
        _workspace.Click(T(1));
        _workspace.Toggle(T(2));
        _workspace.Toggle(T(5));

        _source.Last.Emit(
            Ids(3, 4, 6),
            removed: [new ThreadRemoval(T(1), RemovalReason.LocalAction), new ThreadRemoval(T(2), RemovalReason.LocalAction), new ThreadRemoval(T(5), RemovalReason.LocalAction)]);

        Assert.Equal(Ids(3), _workspace.SelectedThreads);
    }

    [Fact]
    public async Task Local_removal_of_the_last_row_selects_the_row_before_it()
    {
        _source.Data = _ => Mail.Threads(3);
        using ThreadListViewModel list = await Activated();
        _workspace.Click(T(3));

        _source.Last.Emit(Ids(1, 2), removed: [new ThreadRemoval(T(3), RemovalReason.LocalAction)]);

        Assert.Equal(Ids(2), _workspace.SelectedThreads);
    }

    [Fact]
    public async Task Local_removal_that_empties_the_list_leaves_no_selection_and_shows_the_empty_state()
    {
        _source.Data = _ => Mail.Threads(2);
        using ThreadListViewModel list = await Activated();
        _workspace.SelectAll();

        _source.Last.Emit([], removed: [new ThreadRemoval(T(1), RemovalReason.LocalAction), new ThreadRemoval(T(2), RemovalReason.LocalAction)]);

        Assert.Empty(list.Rows);
        Assert.Empty(_workspace.SelectedThreads);
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
    }

    [Fact]
    public async Task Removing_every_loaded_row_while_more_remain_loads_the_next_page_instead_of_showing_the_empty_state()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = Create(pageSize: 2);
        await list.ActivateAsync(_cancellationToken);
        var kinds = new List<ThreadListEmptyKind?>();
        list.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ThreadListViewModel.EmptyKind))
            {
                kinds.Add(list.EmptyKind);
            }
        };

        _source.Last.Emit([], removed: [new ThreadRemoval(T(1), RemovalReason.OtherSource), new ThreadRemoval(T(2), RemovalReason.OtherSource)], hasMore: true);
        await list.CurrentLoad;

        Assert.Equal(Ids(3, 4), list.Rows.Select(row => row.Id));
        Assert.Equal([2, 2], _source.Last.Requests);
        Assert.Null(list.EmptyKind);
        Assert.DoesNotContain(ThreadListEmptyKind.NoThreads, kinds);
    }

    [Fact]
    public async Task While_the_next_page_is_loading_the_list_is_not_empty_and_does_not_ask_again()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = Create(pageSize: 2);
        await list.ActivateAsync(_cancellationToken);
        _source.HoldLoads = true;

        _source.Last.Emit([], removed: [new ThreadRemoval(T(1), RemovalReason.OtherSource), new ThreadRemoval(T(2), RemovalReason.OtherSource)], hasMore: true);
        _source.Last.Emit([], hasMore: true);

        Assert.Empty(list.Rows);
        Assert.True(list.IsLoadingMore);
        Assert.Null(list.EmptyKind);
        Assert.Equal([2, 2], _source.Last.Requests);

        _source.Last.Release();
        await list.CurrentLoad;
        Assert.Equal(Ids(3, 4), list.Rows.Select(row => row.Id));
    }

    [Fact]
    public async Task When_the_next_page_turns_out_to_be_empty_the_empty_state_appears()
    {
        _source.Data = _ => Mail.Threads(2);
        using ThreadListViewModel list = Create(pageSize: 2);
        await list.ActivateAsync(_cancellationToken);

        _source.Last.Emit([], removed: [new ThreadRemoval(T(1), RemovalReason.OtherSource), new ThreadRemoval(T(2), RemovalReason.OtherSource)], hasMore: true);
        await list.CurrentLoad;

        Assert.Empty(list.Rows);
        Assert.False(list.HasMore);
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
    }

    [Fact]
    public async Task A_next_page_that_fails_is_reported_through_the_current_load_and_does_not_leave_a_blank_list()
    {
        _source.Data = _ => Mail.Threads(5);
        using ThreadListViewModel list = Create(pageSize: 2);
        await list.ActivateAsync(_cancellationToken);
        Task firstLoad = list.CurrentLoad;
        var changed = new List<string?>();
        list.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _source.Data = _ => throw new InvalidOperationException("The mail database could not be read.");

        _source.Last.Emit([], removed: [new ThreadRemoval(T(1), RemovalReason.OtherSource), new ThreadRemoval(T(2), RemovalReason.OtherSource)], hasMore: true);

        Assert.NotSame(firstLoad, list.CurrentLoad);
        Assert.Contains(nameof(ThreadListViewModel.CurrentLoad), changed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => list.CurrentLoad);
        Assert.False(list.IsLoadingMore);
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
    }

    [Fact]
    public async Task A_first_page_that_arrives_after_the_view_changed_is_discarded()
    {
        _source.Data = view => view.Kind == MailboxViewKind.Starred ? [Mail.Thread(50)] : Mail.Threads(5);
        _source.HoldLoads = true;
        using ThreadListViewModel list = Create();
        Task activation = list.ActivateAsync(_cancellationToken);
        FakeQuery inbox = _source.Last;

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        FakeQuery starred = _source.Last;
        inbox.Release();
        await activation;

        Assert.Empty(list.Rows);
        Assert.Empty(_workspace.Items);
        Assert.True(list.IsLoading);
        Assert.True(inbox.IsDisposed);

        starred.Release();
        await list.CurrentLoad;
        Assert.Equal(Ids(50), list.Rows.Select(row => row.Id));
        Assert.Equal(Ids(50), _workspace.Items);
    }

    [Fact]
    public async Task A_change_that_arrives_after_the_view_changed_is_discarded()
    {
        var ui = new QueuedSynchronizationContext();
        _source.Data = view => view.Kind == MailboxViewKind.Starred ? [Mail.Thread(50)] : Mail.Threads(3);
        using ThreadListViewModel list = Create(uiContext: ui);
        await list.ActivateAsync(_cancellationToken);
        FakeQuery inbox = _source.Last;

        inbox.Emit(Ids(0, 1, 2, 3), added: [Mail.Thread(0, FixedTimeProvider.Thursday)]);
        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        await list.CurrentLoad;
        ui.RunAll();

        Assert.Equal(Ids(50), list.Rows.Select(row => row.Id));
        Assert.Equal(Ids(50), _workspace.Items);
    }

    [Fact]
    public async Task Changes_are_applied_only_on_the_given_synchronization_context()
    {
        var ui = new QueuedSynchronizationContext();
        _source.Data = _ => Mail.Threads(3);
        using ThreadListViewModel list = Create(uiContext: ui);
        await list.ActivateAsync(_cancellationToken);

        _source.Last.Emit(Ids(0, 1, 2, 3), added: [Mail.Thread(0, FixedTimeProvider.Thursday)]);
        Assert.Equal(3, list.Rows.Count);
        Assert.Equal(1, ui.Pending);

        ui.RunAll();
        Assert.Equal(4, list.Rows.Count);
    }

    [Fact]
    public async Task Switching_views_closes_the_old_query_and_opens_one_for_the_new_view()
    {
        _source.Data = _ => Mail.Threads(3);
        using ThreadListViewModel list = await Activated();
        FakeQuery old = _source.Last;
        MailboxView unread = Inbox with { Filter = ThreadFilter.Unread };

        _workspace.ApplyFilter(ThreadFilter.Unread);
        await list.CurrentLoad;

        Assert.True(old.IsDisposed);
        Assert.Equal(unread, _source.Last.View);
        Assert.True(_source.Last.Generation > old.Generation);
    }

    [Fact]
    public async Task Without_accounts_the_list_explains_that_no_account_was_added()
    {
        _directory.Value = Mail.Directory();
        using ThreadListViewModel list = await Activated();

        Assert.False(list.HasAccounts);
        Assert.Equal(ThreadListEmptyKind.NoAccounts, list.EmptyKind);
        Assert.Equal("尚未新增帳號", list.EmptyTitle);
    }

    [Fact]
    public async Task An_empty_mailbox_a_search_without_results_and_a_filter_without_results_have_different_messages()
    {
        using ThreadListViewModel list = await Activated();
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
        string empty = list.EmptyTitle!;

        _workspace.ApplyFilter(ThreadFilter.Starred);
        await list.CurrentLoad;
        Assert.Equal(ThreadListEmptyKind.NoFilterResults, list.EmptyKind);
        string filtered = list.EmptyTitle!;

        _workspace.Search("季報");
        await list.CurrentLoad;
        Assert.Equal(ThreadListEmptyKind.NoSearchResults, list.EmptyKind);
        Assert.Equal("找不到符合「季報」的郵件", list.EmptyTitle);

        Assert.Equal(3, new[] { empty, filtered, list.EmptyTitle }.Distinct().Count());
        Assert.NotNull(list.EmptyDescription);
    }

    [Fact]
    public async Task The_empty_list_follows_whether_there_are_accounts_an_initial_sync_and_being_offline()
    {
        using ThreadListViewModel list = await Activated();
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);

        _sync.Publish(Mail.Work, AccountSyncState.Syncing);
        Assert.Equal(ThreadListEmptyKind.InitialSync, list.EmptyKind);
        Assert.Equal("正在下載郵件…", list.EmptyTitle);

        // 完成一輪之後不再是初次同步
        _sync.Publish(Mail.Work, AccountSyncState.Offline, lastFullRoundCompletedAt: FixedTimeProvider.Thursday);
        Assert.Equal(ThreadListEmptyKind.Offline, list.EmptyKind);
        Assert.Equal("目前離線", list.EmptyTitle);

        _sync.Publish(Mail.Work, AccountSyncState.Synced, lastFullRoundCompletedAt: FixedTimeProvider.Thursday);
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);

        _directory.Change(Mail.Directory());
        Assert.Equal(ThreadListEmptyKind.NoAccounts, list.EmptyKind);
    }

    [Fact]
    public async Task Another_accounts_initial_sync_does_not_change_a_single_account_view()
    {
        _workspace.NavigateTo(new MailboxView(MailboxViewKind.UnifiedInbox, Mail.Personal));
        using ThreadListViewModel list = await Activated();

        _sync.Publish(Mail.Work, AccountSyncState.Syncing);

        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);

        _sync.Publish(Mail.Personal, AccountSyncState.Syncing);

        Assert.Equal(ThreadListEmptyKind.InitialSync, list.EmptyKind);
    }

    [Fact]
    public async Task An_empty_view_uses_the_wording_of_its_role()
    {
        _directory.Value = new MailboxDirectory(
            [new AccountFolders(Mail.WorkAccount, [new MailFolder(new FolderId(401), "Deleted Items", FolderRole.Trash, false, default, [])])],
            new Dictionary<MailboxViewKind, FolderCounts>());
        using ThreadListViewModel list = await Activated();
        Assert.Equal("收件匣是空的", list.EmptyTitle);

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Drafts));
        await list.CurrentLoad;
        Assert.Equal("沒有草稿", list.EmptyTitle);

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        await list.CurrentLoad;
        Assert.Equal("沒有加上星號的郵件", list.EmptyTitle);

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Folder, Mail.Work, new FolderId(401)));
        await list.CurrentLoad;
        Assert.Equal("垃圾桶是空的", list.EmptyTitle);
    }

    [Fact]
    public async Task A_view_without_wording_of_its_own_uses_the_general_message()
    {
        _directory.Value = new MailboxDirectory(
            [new AccountFolders(Mail.WorkAccount, [new MailFolder(new FolderId(402), "Receipts", FolderRole.General, true, default, [])])],
            new Dictionary<MailboxViewKind, FolderCounts>());
        using ThreadListViewModel list = await Activated();

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.Label, Mail.Work, new FolderId(402)));
        await list.CurrentLoad;

        Assert.Equal("這裡沒有郵件", list.EmptyTitle);
    }

    [Fact]
    public async Task There_is_no_empty_message_while_the_first_page_is_loading()
    {
        _source.HoldLoads = true;
        using ThreadListViewModel list = Create();
        Task activation = list.ActivateAsync(_cancellationToken);

        Assert.True(list.IsLoading);
        Assert.Null(list.EmptyKind);

        _source.Last.Release();
        await activation;
        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
    }

    [Fact]
    public async Task The_account_mark_is_shown_only_when_the_view_spans_several_accounts()
    {
        _source.Data = _ => [Mail.Thread(1, account: Mail.Work), Mail.Thread(2, account: Mail.Personal)];
        using ThreadListViewModel list = await Activated();

        Assert.All(list.Rows, row => Assert.True(row.ShowsAccount));
        Assert.Equal(["青嶼科技", "個人信箱"], list.Rows.Select(row => row.AccountName));
        Assert.Equal([1, 3], list.Rows.Select(row => row.AccountColor));

        _workspace.NavigateTo(new MailboxView(MailboxViewKind.UnifiedInbox, Mail.Work));
        await list.CurrentLoad;
        Assert.All(list.Rows, row => Assert.False(row.ShowsAccount));

        _directory.Change(Mail.Directory(Mail.WorkAccount));
        _workspace.NavigateTo(Inbox);
        await list.CurrentLoad;
        Assert.All(list.Rows, row => Assert.False(row.ShowsAccount));
    }

    [Fact]
    public async Task Refreshing_times_regroups_rows_when_the_day_changes()
    {
        _source.Data = _ => [Mail.Thread(1, FixedTimeProvider.Thursday.AddHours(-1))];
        using ThreadListViewModel list = await Activated();
        Assert.Equal(DateGroupKind.Today, list.Rows[0].DateGroup.Kind);

        _time.Now = FixedTimeProvider.Thursday.AddDays(1);
        list.RefreshTimes();

        Assert.Equal(DateGroupKind.Yesterday, list.Rows[0].DateGroup.Kind);
        Assert.Equal("昨天", list.Rows[0].DateGroupTitle);
    }

    [Fact]
    public async Task Summaries_of_loaded_threads_can_be_looked_up()
    {
        _source.Data = _ => Mail.Threads(3);
        using ThreadListViewModel list = await Activated();

        Assert.Equal(T(2), list.FindThread(T(2))!.Id);
        Assert.Null(list.FindThread(T(9)));
    }

    private ThreadListViewModel Create(int pageSize = 50, SynchronizationContext? uiContext = null) =>
        new(_workspace, _source, _directory, _status, _time, uiContext ?? new InlineSynchronizationContext(), pageSize);

    private async Task<ThreadListViewModel> Activated()
    {
        ThreadListViewModel list = Create();
        await list.ActivateAsync(_cancellationToken);
        return list;
    }
}
