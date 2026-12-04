using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using ManualClock = MailDesk.Presentation.Tests.Reading.ManualTimeProvider;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class DropTargetTests
{
    [Theory]
    [InlineData(10L, MailActionKind.MoveToFolder)]
    [InlineData(11L, MailActionKind.MoveToFolder)]
    [InlineData(16L, MailActionKind.MoveToFolder)]
    [InlineData(17L, MailActionKind.MoveToFolder)]
    [InlineData(12L, MailActionKind.Delete)]
    [InlineData(13L, MailActionKind.MarkJunk)]
    public async Task A_folder_of_a_folder_account_accepts_the_drop_with_the_action_of_its_role(long folder, MailActionKind expected)
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1));

        Assert.Equal(expected, harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, new FolderId(folder))));
    }

    [Theory]
    [InlineData(21L, MailActionKind.MoveToLabel)]
    [InlineData(20L, MailActionKind.MoveToFolder)]
    [InlineData(26L, MailActionKind.MoveToLabel)]
    [InlineData(27L, MailActionKind.MoveToLabel)]
    [InlineData(22L, MailActionKind.Delete)]
    [InlineData(23L, MailActionKind.MarkJunk)]
    public async Task A_collection_of_a_label_account_accepts_the_drop_with_the_action_of_its_role(long folder, MailActionKind expected)
    {
        var facts = new FakeOperationFacts().With(Ops.LabelAccount(), 1);
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, facts, Mail.Thread(1, account: Mail.Personal));

        Assert.Equal(expected, harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Personal, new FolderId(folder))));
    }

    [Theory]
    [InlineData(14L)]
    [InlineData(15L)]
    public async Task Sent_and_drafts_do_not_accept_a_drop(long folder)
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1));

        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, new FolderId(folder))));
    }

    [Fact]
    public async Task The_current_view_does_not_accept_a_drop()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.FolderView(Ops.Projects), Mail.Thread(1));

        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Projects)));
        Assert.NotNull(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Receipts)));
    }

    [Theory]
    [InlineData(MailboxViewKind.UnifiedInbox)]
    [InlineData(MailboxViewKind.Drafts)]
    [InlineData(MailboxViewKind.Sent)]
    [InlineData(MailboxViewKind.AllMail)]
    public async Task Cross_account_views_do_not_accept_a_drop(MailboxViewKind kind)
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.FolderView(Ops.Projects), Mail.Thread(1));

        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.CrossAccount(kind)));
    }

    [Fact]
    public async Task Dropping_on_the_starred_view_adds_a_star()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.FolderView(Ops.Projects), Mail.Thread(1), Mail.Thread(2));
        CrossAccountItemViewModel starred = harness.Ui.CrossAccount(MailboxViewKind.Starred);

        Assert.Equal(MailActionKind.Star, harness.Drops.ActionFor(Ops.Ids(1, 2), starred));

        harness.Drops.Drop(Ops.Ids(1, 2), starred);

        Assert.Equal(MailActionKind.Star, harness.Ui.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Ids(1, 2), harness.Ui.Operations.Last.Threads);
    }

    [Fact]
    public async Task Dropping_on_a_folder_sends_a_drop_on_that_folder_from_the_current_view()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.FolderView(Ops.Inbox), Mail.Thread(1), Mail.Thread(2));

        harness.Drops.Drop(Ops.Ids(1, 2), harness.Ui.Node(Ops.Work, Ops.Projects));

        (MailAction action, MailboxView view, IReadOnlyList<ThreadId> threads, OperationSource source) = harness.Ui.Operations.Last;
        Assert.Equal(MailActionKind.DropOn, action.Kind);
        Assert.Equal(Ops.Projects, action.Target);
        Assert.Equal(Ops.FolderView(Ops.Inbox), view);
        Assert.Equal(Ops.Ids(1, 2), threads);
        Assert.Equal(OperationSource.User, source);
    }

    [Fact]
    public async Task Threads_of_other_accounts_go_along_so_that_the_strategy_skips_them_with_the_reason()
    {
        using var culture = new UiCultureScope("zh-TW");
        var facts = new FakeOperationFacts().With(Ops.FolderAccount(), 1).With(Ops.LabelAccount(), 2);
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, facts, Mail.Thread(1), Mail.Thread(2, account: Mail.Personal));
        harness.Ui.Operations.Result = (_, threads) => new OperationOutcome(
            1,
            [Ops.T(1)],
            [],
            [new SkippedThread(Ops.T(2), SkipReason.OtherAccount)],
            CanUndo: true)
        { Action = MailActionKind.MoveToFolder };

        harness.Drops.Drop(Ops.Ids(1, 2), harness.Ui.Node(Ops.Work, Ops.Projects));

        Assert.Equal(Ops.Ids(1, 2), harness.Ui.Operations.Last.Threads);
        Assert.Contains("屬於其他帳號", harness.Ui.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_of_an_account_none_of_the_dragged_threads_belong_to_does_not_accept()
    {
        var facts = new FakeOperationFacts().With(Ops.FolderAccount(), 1).With(Ops.LabelAccount(), 2);
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, facts, Mail.Thread(1));

        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Personal, Ops.Travel)));

        harness.Drops.Drop(Ops.Ids(1), harness.Ui.Node(Ops.Personal, Ops.Travel));

        Assert.Empty(harness.Ui.Operations.Calls);
    }

    [Theory]
    [InlineData(MailboxViewKind.Drafts)]
    [InlineData(MailboxViewKind.Folder)]
    public async Task Nothing_dragged_out_of_a_drafts_view_is_accepted(MailboxViewKind kind)
    {
        MailboxView view = kind == MailboxViewKind.Drafts ? new MailboxView(MailboxViewKind.Drafts) : Ops.FolderView(Ops.Drafts);
        using DropHarness harness = await DropHarness.CreateAsync(view, Mail.Thread(1));

        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Projects)));
        Assert.Null(harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.CrossAccount(MailboxViewKind.Starred)));
    }

    [Fact]
    public async Task Mail_can_be_dragged_out_of_the_sent_view()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.FolderView(Ops.Sent), Mail.Thread(1));

        Assert.Equal(MailActionKind.Delete, harness.Drops.ActionFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Trash)));
    }

    [Fact]
    public async Task The_cursor_hint_names_the_action_and_for_moves_the_destination()
    {
        using var culture = new UiCultureScope("zh-TW");
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1));

        Assert.Equal("移動：專案", harness.Drops.HintFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Projects)));
        Assert.Equal("移到垃圾桶", harness.Drops.HintFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Trash)));
        Assert.Equal("加上星號", harness.Drops.HintFor(Ops.Ids(1), harness.Ui.CrossAccount(MailboxViewKind.Starred)));
        Assert.Null(harness.Drops.HintFor(Ops.Ids(1), harness.Ui.Node(Ops.Work, Ops.Sent)));
    }

    [Fact]
    public async Task Dragging_a_selected_row_drags_the_selection_and_an_unselected_row_only_itself()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1), Mail.Thread(2), Mail.Thread(3));
        harness.Ui.Workspace.Click(Ops.T(1));
        harness.Ui.Workspace.Toggle(Ops.T(3));

        Assert.Equal(Ops.Ids(1, 3), harness.Ui.Workspace.GetDragItems(Ops.T(3)));
        Assert.Equal(Ops.Ids(2), harness.Ui.Workspace.GetDragItems(Ops.T(2)));
        Assert.Equal(Ops.Ids(1, 3), harness.Ui.Workspace.SelectedThreads);
    }

    [Fact]
    public async Task Hovering_over_a_collapsed_folder_expands_it_after_650_milliseconds()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1));
        FolderNodeViewModel projects = harness.Ui.Node(Ops.Work, Ops.Projects);
        projects.IsExpanded = false;
        var time = new ManualClock(FixedTimeProvider.Thursday);
        using var expansion = new DropHoverExpansion(time, new InlineSynchronizationContext());

        expansion.Hover(projects);
        time.Advance(TimeSpan.FromMilliseconds(649));

        Assert.False(projects.IsExpanded);

        time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.True(projects.IsExpanded);
        Assert.Equal(TimeSpan.FromMilliseconds(650), DropHoverExpansion.Delay);
    }

    [Fact]
    public async Task Leaving_a_folder_before_the_delay_keeps_it_collapsed()
    {
        using DropHarness harness = await DropHarness.CreateAsync(Ops.Unified, Mail.Thread(1));
        FolderNodeViewModel projects = harness.Ui.Node(Ops.Work, Ops.Projects);
        projects.IsExpanded = false;
        var time = new ManualClock(FixedTimeProvider.Thursday);
        using var expansion = new DropHoverExpansion(time, new InlineSynchronizationContext());

        expansion.Hover(projects);
        time.Advance(TimeSpan.FromMilliseconds(400));
        expansion.Hover(harness.Ui.Node(Ops.Work, Ops.Trash));
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(projects.IsExpanded);
    }

    /// <summary>載入了清單與資料夾窗格的操作介面。</summary>
    private sealed class DropHarness : IDisposable
    {
        private DropHarness(OperationHarness harness) => Ui = harness;

        public OperationHarness Ui { get; }

        public MailDropTargets Drops => Ui.Drops;

        public static Task<DropHarness> CreateAsync(MailboxView view, params ThreadSummary[] threads) =>
            CreateAsync(view, null, threads);

        public static async Task<DropHarness> CreateAsync(MailboxView view, FakeOperationFacts? facts, params ThreadSummary[] threads)
        {
            var harness = new DropHarness(new OperationHarness(view, facts));
            await harness.Ui.LoadAsync(threads);
            return harness;
        }

        public void Dispose() => Ui.Dispose();
    }
}
