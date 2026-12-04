using MailDesk.Core.Operations;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class MailOperationServiceTests
{
    [Fact]
    public async Task A_user_command_is_written_as_a_user_batch_on_the_current_view()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), Ops.Ids(1, 2), TestContext.Current.CancellationToken);

        Assert.Equal(MailActionKind.Archive, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.FolderView(Ops.Inbox), harness.Operations.Last.View);
        Assert.Equal(Ops.Ids(1, 2), harness.Operations.Last.Threads);
        Assert.Equal(OperationSource.User, harness.Operations.Last.Source);
    }

    [Fact]
    public async Task The_notice_names_the_action_that_was_really_carried_out()
    {
        using var harness = new OperationHarness();
        harness.Operations.Result = (_, threads) =>
            new OperationOutcome(7, [.. threads], [], [], CanUndo: true) { Action = MailActionKind.Archive };

        using (CultureScope.Chinese())
        {
            await harness.Service.RunAsync(new MailAction(MailActionKind.RemoveFromView), Ops.Ids(1, 2, 3), TestContext.Current.CancellationToken);

            Assert.Equal("已封存 3 個討論串", harness.Message);
        }
    }

    [Fact]
    public async Task A_result_that_can_be_undone_puts_an_undo_button_on_the_notice()
    {
        using var harness = new OperationHarness();

        using (CultureScope.Chinese())
        {
            await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), Ops.Ids(1), TestContext.Current.CancellationToken);

            Assert.Equal("復原", harness.ActionLabel);
            Assert.Equal(MailActionKind.Archive, Assert.Single(harness.Undo.Pushed).Requested);

            await harness.Toasts.InvokeActionAsync();

            Assert.Equal([1L], harness.Undo.Undone);
            Assert.Equal("已復原 1 個討論串的封存", harness.Message);
        }
    }

    [Fact]
    public async Task A_result_that_cannot_be_undone_has_no_undo_button()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));
        harness.Operations.Result = (action, threads) =>
            new OperationOutcome(3, [.. threads], [], [], CanUndo: false) { Action = action.Kind };
        harness.Confirmation.Shown.Clear();

        Task run = harness.Service.RunAsync(new MailAction(MailActionKind.DeletePermanently), Ops.Ids(1), TestContext.Current.CancellationToken);
        harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;

        Assert.Null(harness.ActionLabel);
        Assert.NotNull(harness.Message);
    }

    [Fact]
    public async Task Skipped_conversations_are_counted_and_each_reason_is_named_once()
    {
        using var harness = new OperationHarness();
        harness.Operations.Result = (action, threads) => new OperationOutcome(
            4,
            [threads[0]],
            [],
            [
                new SkippedThread(threads[1], SkipReason.OtherAccount),
                new SkippedThread(threads[2], SkipReason.OtherAccount),
                new SkippedThread(threads[3], SkipReason.NoArchiveFolder),
            ],
            CanUndo: true)
        { Action = action.Kind };

        using (CultureScope.Chinese())
        {
            await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), Ops.Ids(1, 2, 3, 4), TestContext.Current.CancellationToken);

            Assert.Equal("已封存 1 個討論串；略過 3 個：屬於其他帳號、帳號沒有封存資料夾", harness.Message);
        }
    }

    [Fact]
    public async Task When_everything_was_skipped_only_the_reason_is_explained()
    {
        using var harness = new OperationHarness();
        harness.Operations.Result = (_, threads) => new OperationOutcome(
            null,
            [],
            [],
            [.. threads.Select(thread => new SkippedThread(thread, SkipReason.NotApplicableInView))],
            CanUndo: false);

        using (CultureScope.Chinese())
        {
            await harness.Service.RunAsync(new MailAction(MailActionKind.MarkJunk), Ops.Ids(1, 2), TestContext.Current.CancellationToken);

            Assert.Equal("略過 2 個：在這個檢視中不適用", harness.Message);
            Assert.Null(harness.ActionLabel);
        }
    }

    [Fact]
    public async Task When_nothing_needed_changing_the_notice_says_so_and_offers_no_undo()
    {
        using var harness = new OperationHarness();
        harness.Operations.Result = (_, threads) => FakeMailOperations.Nothing(threads);

        using (CultureScope.Chinese())
        {
            await harness.Service.RunAsync(new MailAction(MailActionKind.MarkRead), Ops.Ids(1, 2), TestContext.Current.CancellationToken);

            Assert.Equal("沒有需要變更的討論串", harness.Message);
            Assert.Null(harness.ActionLabel);
            Assert.Null(Assert.Single(harness.Undo.Pushed).Outcome.Batch);
        }
    }

    [Fact]
    public async Task The_notice_is_read_out_once_when_it_appears()
    {
        using var harness = new OperationHarness();

        await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), Ops.Ids(1), TestContext.Current.CancellationToken);

        Assert.Single(harness.Announcer.Announcements);
        Assert.Contains(harness.Message!, Assert.Single(harness.Announcer.Announcements), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_happens_when_there_is_no_target()
    {
        using var harness = new OperationHarness();

        Assert.Null(await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), [], TestContext.Current.CancellationToken));
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task Undoing_from_the_command_tells_the_user_what_was_undone()
    {
        using var harness = new OperationHarness();
        harness.Undo.Push(MailActionKind.MoveToFolder, FakeMailOperations.Changed(new MailAction(MailActionKind.MoveToFolder, Ops.Projects), Ops.Ids(1, 2), 9));

        using (CultureScope.Chinese())
        {
            await harness.Service.UndoLatestAsync(TestContext.Current.CancellationToken);

            Assert.Equal([null], harness.Undo.Undone);
            Assert.Equal("已復原 2 個討論串的移動", harness.Message);
        }
    }

    [Fact]
    public async Task Undoing_explains_that_some_messages_were_no_longer_where_they_had_been()
    {
        using var harness = new OperationHarness();
        UndoEntry entry = harness.Undo.Push(
            MailActionKind.Archive,
            FakeMailOperations.Changed(new MailAction(MailActionKind.Archive), Ops.Ids(1, 2, 3), 5))!;
        harness.Undo.Result = new UndoOutcome(entry, NotRestored: 2);

        using (CultureScope.Chinese())
        {
            await harness.Service.UndoAsync(entry.Batch, TestContext.Current.CancellationToken);

            Assert.Equal("已復原 3 個討論串的封存；有 2 封郵件已不在原處，沒有復原", harness.Message);
        }
    }

    [Fact]
    public async Task Undoing_an_entry_that_is_no_longer_on_the_stack_says_there_is_nothing_to_undo()
    {
        using var harness = new OperationHarness();

        using (CultureScope.Chinese())
        {
            await harness.Service.UndoLatestAsync(TestContext.Current.CancellationToken);

            Assert.Equal("沒有可以復原的操作", harness.Message);
        }
    }

    [Fact]
    public async Task Marking_read_automatically_is_neither_announced_nor_added_to_the_undo_stack()
    {
        using var harness = new OperationHarness();

        await harness.Service.AutoMarkReadAsync(Ops.T(1), TestContext.Current.CancellationToken);

        Assert.Equal(OperationSource.Automatic, harness.Operations.Last.Source);
        Assert.Equal(MailActionKind.MarkRead, harness.Operations.Last.Action.Kind);
        Assert.Empty(harness.Undo.Pushed);
        Assert.Null(harness.Toasts.CurrentToast);
    }

    [Fact]
    public async Task Deleting_permanently_is_confirmed_before_anything_is_written()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));

        using (CultureScope.Chinese())
        {
            Task<OperationOutcome?> run = harness.Service.RunAsync(
                new MailAction(MailActionKind.DeletePermanently),
                Ops.Ids(1, 2, 3),
                TestContext.Current.CancellationToken);

            Assert.Empty(harness.Operations.Calls);
            ConfirmationDialog dialog = harness.Confirmation.Shown[0].Dialog;
            Assert.Equal("永久刪除？", dialog.Title);
            Assert.Equal("永久刪除 3 個討論串", dialog.PrimaryText);
            Assert.Contains("無法復原", dialog.Message, StringComparison.Ordinal);
            Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);

            harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));

            Assert.NotNull(await run);
            Assert.Single(harness.Operations.Calls);
        }
    }

    [Fact]
    public async Task Cancelling_the_confirmation_writes_nothing()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));

        Task<OperationOutcome?> run = harness.Service.RunAsync(
            new MailAction(MailActionKind.DeletePermanently),
            Ops.Ids(1),
            TestContext.Current.CancellationToken);
        harness.Confirmation.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        Assert.Null(await run);
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task Deleting_in_the_bin_view_is_a_permanent_delete_and_is_confirmed_too()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));

        Task<OperationOutcome?> run = harness.Service.RunAsync(new MailAction(MailActionKind.Delete), Ops.Ids(1), TestContext.Current.CancellationToken);

        Assert.Single(harness.Confirmation.Shown);

        harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;

        Assert.Single(harness.Operations.Calls);
    }

    [Fact]
    public async Task Deleting_outside_the_bin_is_not_confirmed()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));

        await harness.Service.RunAsync(new MailAction(MailActionKind.Delete), Ops.Ids(1), TestContext.Current.CancellationToken);

        Assert.Empty(harness.Confirmation.Shown);
        Assert.Single(harness.Operations.Calls);
    }

    [Fact]
    public async Task A_failed_write_is_reported_and_not_swallowed()
    {
        using var harness = new OperationHarness();
        harness.Operations.Failure = new InvalidOperationException("write failed");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await harness.Service.RunAsync(new MailAction(MailActionKind.Archive), Ops.Ids(1), TestContext.Current.CancellationToken));

        Assert.Null(harness.Toasts.CurrentToast);
    }
}
