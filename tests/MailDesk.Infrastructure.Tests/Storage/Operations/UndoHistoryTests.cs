using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 復原堆疊與復原一個批次的寫入：哪些結果進入堆疊、堆疊的上限與順序、取消還沒送出的操作、
/// 反向操作的寫入與繫結、部分失敗與略過，以及帳號被移除之後的行為。
/// </summary>
public sealed class UndoHistoryTests : IDisposable
{
    private static readonly MailboxView Inbox = new(MailboxViewKind.UnifiedInbox);
    private static readonly MailboxView Everything = new(MailboxViewKind.AllMail);
    private static readonly OperationFailure Refused = OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly);

    private readonly MailFixture _fixture = new();
    private readonly MailOperations _operations;
    private readonly UndoHistory _undo;
    private int _changed;

    public UndoHistoryTests()
    {
        _operations = new MailOperations(_fixture.Storage, _fixture.Operations, new MailActionPlanner());
        _undo = new UndoHistory(_fixture.Storage, _fixture.Operations, NullLogger<UndoHistory>.Instance);
        _undo.Changed += (_, _) => _changed++;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Only_a_users_reversible_batch_enters_the_stack()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);

        OperationOutcome automatic = await PerformAsync(MailActionKind.MarkRead, Inbox, message.Thread, OperationSource.Automatic);
        Assert.NotNull(automatic.Batch);
        Assert.Null(_undo.Push(MailActionKind.MarkRead, automatic));

        OperationOutcome undone = await PerformAsync(MailActionKind.MarkUnread, Inbox, message.Thread, OperationSource.Undo);
        Assert.NotNull(undone.Batch);
        Assert.Null(_undo.Push(MailActionKind.MarkUnread, undone));

        Assert.False(_undo.CanUndo);
        Assert.Equal(0, _changed);

        OperationOutcome asked = await PerformAsync(MailActionKind.MarkRead, Inbox, message.Thread, OperationSource.User);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.MarkRead, asked));

        Assert.Equal(asked.Batch, entry.Batch);
        Assert.Equal(MailActionKind.MarkRead, entry.Action);
        Assert.Equal(1, entry.ThreadCount);
        Assert.True(_undo.CanUndo);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void A_result_without_operations_is_refused_and_the_requested_action_describes_the_entry()
    {
        Assert.Null(_undo.Push(MailActionKind.Archive, new OperationOutcome(null, [], [], [], CanUndo: true)));

        UndoEntry entry = Assert.IsType<UndoEntry>(
            _undo.Push(MailActionKind.RemoveFromView, new OperationOutcome(7, [new ThreadId(1)], [], [], CanUndo: true)));

        Assert.Equal(MailActionKind.RemoveFromView, entry.Action);
    }

    [Fact]
    public async Task The_oldest_entry_is_dropped_once_the_stack_is_full()
    {
        for (int i = 1; i <= 51; i++)
        {
            _undo.Push(MailActionKind.Archive, new OperationOutcome(i, [new ThreadId(i)], [], [], CanUndo: true));
        }

        Assert.Equal(51, _changed);
        _changed = 0;

        // 最舊的項目已經不在堆疊中：找不到它，也就沒有任何改變
        Assert.Null(await _undo.UndoAsync(1, Token));
        Assert.Equal(0, _changed);

        // 第二舊的還在：它離開堆疊，而它的批次早已不存在，所以沒有東西可以復原
        Assert.Null(await _undo.UndoAsync(2, Token));
        Assert.Equal(1, _changed);
    }

    [Fact]
    public async Task Undoing_an_entry_that_is_not_on_top_leaves_the_order_of_the_others_alone()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage first = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage second = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        StoredMessage third = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<c@test>"), uid: 7);
        UndoEntry one = await StarAsync(first);
        UndoEntry two = await StarAsync(second);
        UndoEntry three = await StarAsync(third);
        _changed = 0;

        UndoOutcome outcome = Assert.IsType<UndoOutcome>(await _undo.UndoAsync(two.Batch, Token));

        Assert.Equal(two, outcome.Entry);
        Assert.Equal(1, _changed);
        Assert.Equal(three, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).Entry);
        Assert.Equal(one, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).Entry);
        Assert.Null(await _undo.UndoLatestAsync(Token));
        Assert.False(_undo.CanUndo);
    }

    [Fact]
    public async Task An_entry_that_is_no_longer_in_the_stack_cannot_be_undone_again()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        UndoEntry entry = await StarAsync(message);

        Assert.NotNull(await _undo.UndoAsync(entry.Batch, Token));
        Assert.Null(await _undo.UndoAsync(entry.Batch, Token));
    }

    [Fact]
    public async Task Undoing_an_operation_that_was_not_sent_cancels_it_and_writes_no_reverse_operation()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        OperationOutcome outcome = await PerformAsync(MailActionKind.Archive, Inbox, message.Thread, OperationSource.User);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.Archive, outcome));
        Assert.Equal([archive.Value], _fixture.Collections(message.Thread));

        UndoOutcome undone = Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token));

        Assert.Equal(entry, undone.Entry);
        Assert.Equal(0, undone.NotRestored);
        Assert.Equal(["cancelled"], _fixture.Query<string>("SELECT state FROM operation"));
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation_batch WHERE source = 'undo'"));
        Assert.Equal([inbox.Value], _fixture.Collections(message.Thread));
        Assert.Equal((1L, 1L), _fixture.Counts(inbox));
        Assert.Equal((0L, 0L), _fixture.Counts(archive));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Undoing_a_move_sends_every_copy_back_to_the_folder_it_came_from()
    {
        (AccountId account, FolderId inbox, FolderId trash, _) = await ImapAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, work, 1, 9, PlacementFlagSet.None));

        OperationOutcome outcome = await PerformAsync(MailActionKind.Delete, Everything, message.Thread, OperationSource.User);
        _undo.Push(MailActionKind.Delete, outcome);
        List<(long Id, long Folder)> moves = _fixture.Query<(long, long)>("SELECT id, folder_id FROM operation ORDER BY id");
        Assert.Equal(2, moves.Count);
        Assert.Equal([inbox.Value, work.Value], moves.Select(m => m.Folder).Order());
        await BindAsync(moves[0].Id, message.Id, trash, 100);
        await BindAsync(moves[1].Id, message.Id, trash, 101);
        Assert.Equal([trash.Value], _fixture.Collections(message.Thread));

        Assert.Equal(0, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).NotRestored);

        // 每份副本各自回到自己的來源資料夾：原批次每個來源資料夾是一個操作，所以逐操作由後往前反向就成立
        Assert.Equal(
            [(trash.Value, 101L, moves[1].Folder), (trash.Value, 100L, moves[0].Folder)],
            _fixture.Query<(long, long, long)>(
                "SELECT o.folder_id, t.uid, o.destination_id FROM operation o JOIN operation_target t ON t.operation_id = o.id"
                + " WHERE o.batch_id IN (SELECT id FROM operation_batch WHERE source = 'undo') ORDER BY o.id"));
        Assert.Equal([inbox.Value, work.Value], _fixture.Collections(message.Thread).Order());
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Undoing_a_gmail_delete_moves_the_message_back_and_puts_its_labels_on_again()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId inboxLabel, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, all, Gmail("<a@test>"), uid: 5);
        await _fixture.WriteAsync(t => _fixture.Store.SetLabels(t, message.Id, [inboxLabel, work]));

        OperationOutcome outcome = await PerformAsync(MailActionKind.Delete, Inbox, message.Thread, OperationSource.User);
        _undo.Push(MailActionKind.Delete, outcome);
        long move = _fixture.Query<long>("SELECT id FROM operation").Single();
        await BindAsync(move, message.Id, trash, 100);
        Assert.Equal([trash.Value], _fixture.Collections(message.Thread));

        Assert.Equal(0, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).NotRestored);

        List<(long Id, string Kind, long? DependsOn, long? Label)> reverse = _fixture.Query<(long, string, long?, long?)>(
            "SELECT id, kind, depends_on, label_id FROM operation WHERE batch_id IN (SELECT id FROM operation_batch WHERE source = 'undo') ORDER BY id");
        Assert.Equal(3, reverse.Count);
        Assert.Equal("move", reverse[0].Kind);
        Assert.All(reverse.Skip(1), operation => Assert.Equal(reverse[0].Id, operation.DependsOn));
        Assert.Equal([inboxLabel.Value, work.Value], reverse.Skip(1).Select(o => o.Label!.Value).Order());
        Assert.Equal([all.Value, inboxLabel.Value, work.Value], _fixture.Collections(message.Thread).Order());
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_move_that_is_still_being_sent_gets_a_reverse_operation_that_depends_on_it()
    {
        (AccountId account, FolderId inbox, FolderId trash, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        OperationOutcome outcome = await PerformAsync(MailActionKind.Delete, Inbox, message.Thread, OperationSource.User);
        _undo.Push(MailActionKind.Delete, outcome);
        long move = _fixture.Query<long>("SELECT id FROM operation").Single();
        await _fixture.WriteAsync(t => _fixture.Operations.BeginSending(t, move, destinationUidNext: 90), ChangeOrigin.LocalAction);

        Assert.Equal(0, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).NotRestored);

        long reverse = Reverse();
        Assert.Equal(move, _fixture.Scalar<long>("SELECT depends_on FROM operation WHERE id = @id", new { id = reverse }));
        Assert.Null(_fixture.Query<long?>("SELECT uid_validity FROM operation WHERE id = @id", new { id = reverse }).Single());

        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, move), ChangeOrigin.LocalAction);
        await BindAsync(move, message.Id, trash, 100, alreadyLeft: true);

        Assert.Equal(1L, _fixture.Scalar<long>("SELECT uid_validity FROM operation WHERE id = @id", new { id = reverse }));
        Assert.Equal(100L, _fixture.Scalar<long>("SELECT uid FROM operation_target WHERE operation_id = @id", new { id = reverse }));
        Assert.Equal([inbox.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_reverse_operation_is_cancelled_when_the_move_it_depends_on_fails()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        OperationOutcome outcome = await PerformAsync(MailActionKind.Delete, Inbox, message.Thread, OperationSource.User);
        _undo.Push(MailActionKind.Delete, outcome);
        long move = _fixture.Query<long>("SELECT id FROM operation").Single();
        await _fixture.WriteAsync(t => _fixture.Operations.BeginSending(t, move, destinationUidNext: 90), ChangeOrigin.LocalAction);
        await _undo.UndoLatestAsync(Token);
        long reverse = Reverse();

        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, move, Refused));

        Assert.Equal("cancelled", _fixture.State(reverse));
        Assert.Equal([inbox.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_failed_operation_is_abandoned_and_only_the_targets_that_were_applied_are_reversed()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage applied = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage skipped = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        StoredMessage stuck = await _fixture.DeliverAsync(account, archive, TestMail.Message("<c@test>"), uid: 7);
        OperationOutcome outcome = await PerformAsync(
            MailActionKind.MarkRead, Inbox, [applied.Thread, skipped.Thread, stuck.Thread], OperationSource.User);
        _undo.Push(MailActionKind.MarkRead, outcome);

        // 收件匣的操作完成，其中一個目標略過；封存資料夾的操作失敗
        List<long> written = _fixture.Query<long>("SELECT id FROM operation ORDER BY id");
        Assert.Equal(2, written.Count);
        Assert.Equal([inbox.Value, archive.Value], written.Select(id => _fixture.Scalar<long>("SELECT folder_id FROM operation WHERE id = @id", new { id })));
        long missing = _fixture.Query<long>(
            "SELECT id FROM operation_target WHERE operation_id = @id ORDER BY id", new { id = written[0] })[1];
        await _fixture.WriteAsync(t => _fixture.Operations.Complete(
            t, written[0], new Dictionary<long, TargetOutcome> { [missing] = TargetOutcome.Skipped }));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, written[1], Refused));

        Assert.Equal(0, Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token)).NotRestored);

        Assert.Equal("cancelled", _fixture.State(written[1]));
        Assert.Equal(
            [(applied.Id.Value, 5L)],
            _fixture.Query<(long, long)>(
                "SELECT t.message_id, t.uid FROM operation o JOIN operation_target t ON t.operation_id = o.id"
                + " WHERE o.batch_id IN (SELECT id FROM operation_batch WHERE source = 'undo')"));
        Assert.True(_fixture.Flags(applied.Id).Unread);
        Assert.True(_fixture.Flags(skipped.Id).Unread);
        Assert.True(_fixture.Flags(stuck.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_target_that_was_moved_away_afterwards_is_counted_and_gets_no_reverse_operation()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage restored = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage gone = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        OperationOutcome outcome = await PerformAsync(MailActionKind.MarkRead, Inbox, [restored.Thread, gone.Thread], OperationSource.User);
        _undo.Push(MailActionKind.MarkRead, outcome);
        long marked = _fixture.Query<long>("SELECT id FROM operation").Single();
        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, marked));

        // 之後這封郵件被搬走：它的副本已經不是有效副本，沒有東西可以還原
        await PerformAsync(MailActionKind.Archive, Inbox, gone.Thread, OperationSource.User);
        long moved = _fixture.Query<long>("SELECT id FROM operation ORDER BY id")[^1];
        await BindAsync(moved, gone.Id, archive, 70, flags: PlacementFlagSet.Seen);

        UndoOutcome undone = Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token));

        Assert.Equal(1, undone.NotRestored);
        Assert.Equal(
            [(restored.Id.Value, 5L)],
            _fixture.Query<(long, long)>(
                "SELECT t.message_id, t.uid FROM operation o JOIN operation_target t ON t.operation_id = o.id"
                + " WHERE o.batch_id IN (SELECT id FROM operation_batch WHERE source = 'undo')"));
        Assert.True(_fixture.Flags(restored.Id).Unread);
        Assert.False(_fixture.Flags(gone.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_entry_whose_accounts_were_all_removed_is_dropped_and_the_next_one_is_undone()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        AccountId other = await _fixture.AddAccountAsync("other@example.com");
        FolderId otherInbox = await _fixture.CollectionAsync(other, "INBOX", CollectionRole.Inbox);
        StoredMessage kept = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage removed = await _fixture.DeliverAsync(other, otherInbox, TestMail.Message("<b@test>"), uid: 5);
        UndoEntry first = await StarAsync(kept);
        UndoEntry second = await StarAsync(removed);

        await _fixture.WriteAsync(t => _fixture.Store.DeleteAccount(t, other));
        _changed = 0;

        // 堆疊中仍然有項目，所以 edit.undo 仍然可用：丟棄已經沒有操作的項目，復原下一個
        Assert.True(_undo.CanUndo);
        UndoOutcome undone = Assert.IsType<UndoOutcome>(await _undo.UndoLatestAsync(Token));

        Assert.Equal(first, undone.Entry);
        Assert.Equal(2, _changed);
        Assert.False(_undo.CanUndo);
        Assert.Null(await _undo.UndoAsync(second.Batch, Token));
        Assert.False(_fixture.Flags(kept.Id).Starred);
        _fixture.AssertConsistent();
    }

    private static IncomingMessage Gmail(string messageId) =>
        TestMail.Message(messageId, providerMessageId: "1", providerThreadId: "1");

    /// <summary>反向批次中唯一的操作。</summary>
    private long Reverse() =>
        _fixture.Query<long>("SELECT id FROM operation WHERE batch_id IN (SELECT id FROM operation_batch WHERE source = 'undo')").Single();

    private ValueTask<OperationOutcome> PerformAsync(MailActionKind kind, MailboxView view, ThreadId thread, OperationSource source) =>
        PerformAsync(kind, view, [thread], source);

    private ValueTask<OperationOutcome> PerformAsync(MailActionKind kind, MailboxView view, IReadOnlyList<ThreadId> threads, OperationSource source) =>
        _operations.PerformAsync(new MailAction(kind), view, threads, source, Token);

    /// <summary>加上星號並把結果放進堆疊；堆疊的順序與項目的測試用它產生彼此獨立的批次。</summary>
    private async Task<UndoEntry> StarAsync(StoredMessage message)
    {
        OperationOutcome outcome = await PerformAsync(MailActionKind.Star, Inbox, message.Thread, OperationSource.User);
        return Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.Star, outcome));
    }

    /// <summary>模擬執行者把一個搬移送到伺服器並在目的地繫結。</summary>
    private async Task BindAsync(
        long operation,
        MessageId message,
        FolderId destination,
        long uid,
        bool alreadyLeft = false,
        PlacementFlagSet flags = PlacementFlagSet.None)
    {
        if (!alreadyLeft)
        {
            await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, operation), ChangeOrigin.LocalAction);
        }

        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message, destination, 1, uid, flags));
        await _fixture.WriteAsync(
            t => _fixture.Operations.BindMove(t, operation, new Dictionary<MessageId, IReadOnlyList<BoundCopy>> { [message] = [new BoundCopy(1, uid)] }),
            ChangeOrigin.LocalAction);
    }

    private async Task<(AccountId Account, FolderId Inbox, FolderId Trash, FolderId Archive)> ImapAsync()
    {
        AccountId account = await _fixture.AddAccountAsync();
        return (
            account,
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox),
            await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive));
    }

    private async Task<(AccountId Account, FolderId All, FolderId Trash, FolderId Inbox, FolderId Work)> GmailAsync()
    {
        AccountId account = await _fixture.AddAccountAsync("gmail@example.com", usesLabels: true);
        return (
            account,
            await _fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All),
            await _fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label),
            await _fixture.CollectionAsync(account, "Work", CollectionRole.General, CollectionKind.Label));
    }
}
