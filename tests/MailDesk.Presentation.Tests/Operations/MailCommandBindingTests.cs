using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class MailCommandBindingTests
{
    [Theory]
    [InlineData(CommandIds.Archive, MailActionKind.Archive)]
    [InlineData(CommandIds.Delete, MailActionKind.Delete)]
    [InlineData(CommandIds.MarkRead, MailActionKind.MarkRead)]
    [InlineData(CommandIds.MarkUnread, MailActionKind.MarkUnread)]
    [InlineData(CommandIds.MarkJunk, MailActionKind.MarkJunk)]
    [InlineData(CommandIds.MarkNotJunk, MailActionKind.MarkNotJunk)]
    [InlineData(CommandIds.RemoveFromView, MailActionKind.RemoveFromView)]
    public void Every_conversation_command_runs_its_action_on_the_selection(string commandId, MailActionKind expected)
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        Execute(harness, commandId, Ops.Ids(1, 2));

        Assert.Equal(expected, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Ids(1, 2), harness.Operations.Last.Threads);
    }

    [Theory]
    [InlineData(false, false, MailActionKind.Star)]
    [InlineData(true, false, MailActionKind.Star)]
    [InlineData(true, true, MailActionKind.Unstar)]
    public async Task Toggling_the_star_sends_an_explicit_value_for_the_whole_selection(bool first, bool second, MailActionKind expected)
    {
        using var harness = new OperationHarness();
        await harness.LoadAsync(Mail.Thread(1, starred: first), Mail.Thread(2, starred: second));

        Execute(harness, CommandIds.ToggleStar, Ops.Ids(1, 2));

        Assert.Equal(expected, harness.Operations.Last.Action.Kind);
    }

    [Theory]
    [InlineData(true, MailActionKind.MarkRead)]
    [InlineData(false, MailActionKind.MarkUnread)]
    public async Task A_row_is_marked_read_or_unread_by_its_own_state(bool unread, MailActionKind expected)
    {
        using var harness = new OperationHarness();
        await harness.LoadAsync(Mail.Thread(1, unread: unread));

        Assert.Equal(expected, harness.Bindings.ReadKind(Ops.T(1)));
    }

    [Fact]
    public void A_single_message_command_acts_on_the_message_that_has_focus()
    {
        using var harness = new OperationHarness();

        Execute(harness, CommandIds.MessageMarkUnread, new MessageTarget(Ops.T(1), new MessageId(77)));

        Assert.Equal(MailActionKind.MarkUnread, harness.Operations.Last.Action.Kind);
        Assert.Equal(new MessageId(77), harness.Operations.Last.Action.Message);
        Assert.Equal(Ops.Ids(1), harness.Operations.Last.Threads);
    }

    [Fact]
    public void Without_a_focused_message_a_single_message_command_acts_on_the_last_one_shown()
    {
        using var harness = new OperationHarness();
        harness.Bindings.ResolveLastMessage = _ => new MessageId(5);

        Execute(harness, CommandIds.MessageDelete, new MessageTarget(Ops.T(1), null));

        Assert.Equal(MailActionKind.Delete, harness.Operations.Last.Action.Kind);
        Assert.Equal(new MessageId(5), harness.Operations.Last.Action.Message);
    }

    [Fact]
    public void A_single_message_command_does_nothing_while_no_message_can_be_named()
    {
        using var harness = new OperationHarness();

        Execute(harness, CommandIds.MessageToggleStar, new MessageTarget(Ops.T(1), null));

        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public void The_move_and_label_commands_open_their_pickers_with_the_selection()
    {
        using var harness = new OperationHarness(Ops.LabelView(Ops.Travel));
        List<ThreadId> move = [];
        List<ThreadId> label = [];
        harness.Bindings.OpenMovePicker = threads => move.AddRange(threads);
        harness.Bindings.OpenLabelPicker = threads => label.AddRange(threads);

        Execute(harness, CommandIds.Move, Ops.Ids(1, 2));
        Execute(harness, CommandIds.Label, Ops.Ids(3));

        Assert.Equal(Ops.Ids(1, 2), move);
        Assert.Equal(Ops.Ids(3), label);
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task Undo_runs_the_latest_entry()
    {
        using var harness = new OperationHarness();
        harness.Undo.Push(MailActionKind.Archive, FakeMailOperations.Changed(new MailAction(MailActionKind.Archive), Ops.Ids(1), 3));

        harness.Registry.Get(CommandIds.Undo);
        Execute(harness, CommandIds.Undo, target: null);
        await Task.Yield();

        Assert.Equal([null], harness.Undo.Undone);
    }

    [Fact]
    public async Task A_failure_during_a_command_is_handed_to_the_failure_handler()
    {
        using var harness = new OperationHarness();
        harness.Operations.Failure = new InvalidOperationException("write failed");

        Execute(harness, CommandIds.Archive, Ops.Ids(1));
        await Task.Yield();

        Assert.IsType<InvalidOperationException>(Assert.Single(harness.Failures));
    }

    [Fact]
    public async Task Marking_read_keeps_the_conversation_in_the_unread_filter()
    {
        using var harness = new OperationHarness(Ops.Unified with { Filter = ThreadFilter.Unread });
        await harness.LoadAsync(Mail.Thread(1, unread: true), Mail.Thread(2, unread: true));
        harness.Workspace.Click(Ops.T(1));

        Execute(harness, CommandIds.MarkRead, Ops.Ids(1));
        harness.Source.Last.Emit(Ops.Ids(2), removed: [new ThreadRemoval(Ops.T(1), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(1, 2), harness.List.Rows.Select(row => row.Id));
        Assert.False(harness.List.Rows[0].IsUnread);

        // 2.4 第 2 點對留下的討論串不適用：選取不前進到相鄰項目
        Assert.Equal(Ops.Ids(1), harness.Workspace.SelectedThreads);
    }

    [Fact]
    public async Task Another_action_lets_the_conversation_leave_the_unread_filter()
    {
        using var harness = new OperationHarness(Ops.Unified with { Filter = ThreadFilter.Unread });
        await harness.LoadAsync(Mail.Thread(1, unread: true), Mail.Thread(2, unread: true));
        Execute(harness, CommandIds.MarkRead, Ops.Ids(1));

        Execute(harness, CommandIds.Archive, Ops.Ids(1));
        harness.Source.Last.Emit(Ops.Ids(2), removed: [new ThreadRemoval(Ops.T(1), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(2), harness.List.Rows.Select(row => row.Id));
    }

    [Fact]
    public async Task Outside_the_unread_filter_nothing_is_kept()
    {
        using var harness = new OperationHarness();
        await harness.LoadAsync(Mail.Thread(1, unread: true), Mail.Thread(2, unread: true));

        Execute(harness, CommandIds.MarkRead, Ops.Ids(1));
        harness.Source.Last.Emit(Ops.Ids(2), removed: [new ThreadRemoval(Ops.T(1), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(2), harness.List.Rows.Select(row => row.Id));
    }

    private static void Execute(OperationHarness harness, string commandId, IReadOnlyList<ThreadId> threads) =>
        Execute(harness, commandId, new CommandTarget(CommandTargetKind.SelectedConversations, [.. threads.Cast<object>()]));

    private static void Execute(OperationHarness harness, string commandId, MessageTarget message) =>
        Execute(harness, commandId, new CommandTarget(CommandTargetKind.SingleMessage, [message]));

    private static void Execute(OperationHarness harness, string commandId, CommandTarget? target)
    {
        var dispatcher = new CommandDispatcher(harness.Registry, new DirectContext(target));
        Assert.True(dispatcher.Execute(commandId).IsAvailable);
    }

    /// <summary>直接提供作用對象的工作脈絡；這裡測的是執行，不是可用性。</summary>
    private sealed class DirectContext(CommandTarget? target) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => target?.Kind == kind ? target : null;
    }
}
