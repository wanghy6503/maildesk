using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 本機封存的郵件操作經由一般的郵件操作入口：已讀、星號、搬移與永久刪除只改本機副本並立即完成，
/// 日誌中沒有任何等待送出的操作（同步執行者因此不會送出命令）；已讀、星號與搬移可以復原，永久刪除不能。
/// 與有伺服器的帳號的討論串一起操作時共用一個批次。
/// </summary>
public sealed class LocalArchiveOperationsTests : IDisposable
{
    private static readonly MailboxView Everything = new(MailboxViewKind.AllMail);
    private static readonly MailboxView Starred = new(MailboxViewKind.Starred);

    private readonly MailFixture _fixture = new();
    private readonly MailOperations _operations;
    private readonly UndoHistory _undo;

    public LocalArchiveOperationsTests()
    {
        _operations = new MailOperations(_fixture.Storage, _fixture.Operations, new MailActionPlanner(), _fixture.Store);
        _undo = new UndoHistory(_fixture.Storage, _fixture.Operations, NullLogger<UndoHistory>.Instance, _fixture.Store);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Marking_read_and_unread_changes_only_the_local_copy_and_leaves_nothing_to_send()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1, PlacementFlagSet.None);

        OperationOutcome read = await PerformAsync(new MailAction(MailActionKind.MarkRead), Folder(archive, imported), message.Thread);

        Assert.Equal([message.Thread], read.Changed);
        Assert.Equal(MailActionKind.MarkRead, read.Action);
        Assert.True(read.CanUndo);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT flags FROM placement"));
        Assert.Equal((1, 0), _fixture.Counts(imported));
        AssertNothingToSend();
        Assert.Equal(
            ("set_flag", "done", "seen", 1L, (long?)null),
            _fixture.Query<(string, string, string, long, long?)>("SELECT kind, state, flag, value, uid_validity FROM operation").Single());

        await PerformAsync(new MailAction(MailActionKind.MarkUnread), Folder(archive, imported), message.Thread);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT flags FROM placement"));
        AssertNothingToSend();
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Starring_puts_the_thread_in_the_starred_views_and_removing_it_from_the_starred_view_unstars()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        await PerformAsync(new MailAction(MailActionKind.Star), Folder(archive, imported), message.Thread);
        Assert.Equal((1, 0), _fixture.Counts(_fixture.Views(archive).Starred));

        OperationOutcome removed = await PerformAsync(new MailAction(MailActionKind.RemoveFromView), Starred, message.Thread);
        Assert.Equal(MailActionKind.Unstar, removed.Action);
        Assert.Equal((0, 0), _fixture.Counts(_fixture.Views(archive).Starred));
        AssertNothingToSend();
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Moving_between_archive_folders_is_immediate_and_undo_moves_it_back()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        FolderId projects = await _fixture.WriteAsync(t => _fixture.Store.AddArchiveFolder(t, archive, "Projects"));
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        OperationOutcome moved = await PerformAsync(new MailAction(MailActionKind.MoveToFolder, projects), Folder(archive, imported), message.Thread);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.MoveToFolder, moved));

        Assert.Equal(projects.Value, _fixture.Scalar<long>("SELECT folder_id FROM placement"));
        Assert.Equal(((0L, 0L), (1L, 0L)), (_fixture.Counts(imported), _fixture.Counts(projects)));
        AssertNothingToSend();

        UndoOutcome? undone = await _undo.UndoAsync(entry.Batch, Token);
        Assert.Equal(0, undone?.NotRestored);
        Assert.Equal(imported.Value, _fixture.Scalar<long>("SELECT folder_id FROM placement"));
        AssertNothingToSend();
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Undo_restores_the_previous_flags_and_skips_messages_deleted_since()
    {
        (_, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage first = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1, PlacementFlagSet.None);
        ArchivedMessage second = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<b@example.com>"), seed: 2, PlacementFlagSet.None);

        OperationOutcome read = await PerformAsync(new MailAction(MailActionKind.MarkRead), Everything, first.Thread, second.Thread);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.MarkRead, read));
        await _fixture.WriteAsync(t => _fixture.Store.DeleteArchiveMessages(t, [second.Message]));

        UndoOutcome? undone = await _undo.UndoAsync(entry.Batch, Token);

        // 永久刪除的郵件連同它在日誌中的目標一起消失，沒有可以還原的東西
        Assert.Equal(0, undone?.NotRestored);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT flags FROM placement WHERE message_id = @id", new { id = first.Message.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Undoing_a_move_reports_a_message_that_was_moved_again_and_leaves_it_where_it_is()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        FolderId projects = await _fixture.WriteAsync(t => _fixture.Store.AddArchiveFolder(t, archive, "Projects"));
        FolderId later = await _fixture.WriteAsync(t => _fixture.Store.AddArchiveFolder(t, archive, "Later"));
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);
        OperationOutcome moved = await PerformAsync(new MailAction(MailActionKind.MoveToFolder, projects), Folder(archive, imported), message.Thread);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.MoveToFolder, moved));
        await PerformAsync(new MailAction(MailActionKind.MoveToFolder, later), Folder(archive, projects), message.Thread);

        UndoOutcome? undone = await _undo.UndoAsync(entry.Batch, Token);

        Assert.Equal(1, undone?.NotRestored);
        Assert.Equal(later.Value, _fixture.Scalar<long>("SELECT folder_id FROM placement"));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Delete_is_permanent_cannot_be_undone_and_writes_no_operation()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        OperationOutcome deleted = await PerformAsync(new MailAction(MailActionKind.Delete), Folder(archive, imported), message.Thread);

        Assert.Equal(MailActionKind.DeletePermanently, deleted.Action);
        Assert.False(deleted.CanUndo);
        Assert.Null(_undo.Push(MailActionKind.Delete, deleted));
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM operation"));
        Assert.Equal((0, 0), _fixture.Counts(imported));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task In_a_folder_view_only_the_messages_in_that_folder_are_moved_or_deleted()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        FolderId projects = await _fixture.WriteAsync(t => _fixture.Store.AddArchiveFolder(t, archive, "Projects"));
        ArchivedMessage root = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<root@example.com>"), seed: 1);
        ArchivedMessage reply = await LocalArchiveStoreTests.ImportAsync(_fixture, projects, TestMail.Message("<reply@example.com>", inReplyTo: ["<root@example.com>"]), seed: 2);
        Assert.Equal(root.Thread, reply.Thread);

        await PerformAsync(new MailAction(MailActionKind.Delete), Folder(archive, projects), root.Thread);

        Assert.Equal([root.Message.Value], _fixture.Query<long>("SELECT id FROM message"));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Server_roles_are_skipped_for_the_archive()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);

        OperationOutcome archived = await PerformAsync(new MailAction(MailActionKind.Archive), Folder(archive, imported), message.Thread);
        OperationOutcome junk = await PerformAsync(new MailAction(MailActionKind.MarkJunk), Folder(archive, imported), message.Thread);

        Assert.Equal(new SkippedThread(message.Thread, SkipReason.NoArchiveFolder), Assert.Single(archived.Skipped));
        Assert.Equal(new SkippedThread(message.Thread, SkipReason.NoJunkFolder), Assert.Single(junk.Skipped));
        Assert.Null(archived.Batch);
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM operation"));
    }

    [Fact]
    public async Task A_selection_across_a_server_account_and_the_archive_shares_one_batch_and_one_undo()
    {
        AccountId server = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(server, "INBOX", CollectionRole.Inbox);
        StoredMessage remote = await _fixture.DeliverAsync(server, inbox, TestMail.Message("<remote@example.com>"), uid: 7);
        (_, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage local = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<local@example.com>"), seed: 1, PlacementFlagSet.None);

        OperationOutcome read = await PerformAsync(new MailAction(MailActionKind.MarkRead), Everything, remote.Thread, local.Thread);
        UndoEntry entry = Assert.IsType<UndoEntry>(_undo.Push(MailActionKind.MarkRead, read));

        Assert.Equal([remote.Thread, local.Thread], read.Changed);
        Assert.Equal(MailActionKind.MarkRead, read.Action);
        Assert.Equal(
            [(server.Value, "pending"), (_fixture.Scalar<long>("SELECT id FROM account WHERE kind = 'local_archive'"), "done")],
            _fixture.Query<(long, string)>("SELECT account_id, state FROM operation WHERE batch_id = @batch ORDER BY id", new { batch = read.Batch }));
        Assert.Equal(2, _fixture.Scalar<long>("SELECT thread_count FROM operation_batch WHERE id = @batch", new { batch = read.Batch }));

        UndoOutcome? undone = await _undo.UndoAsync(entry.Batch, Token);
        Assert.NotNull(undone);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT flags FROM placement WHERE message_id = @id", new { id = local.Message.Value }));
        Assert.Equal("cancelled", _fixture.Scalar<string>("SELECT state FROM operation WHERE account_id = @a", new { a = server.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Without_the_mail_store_archive_threads_are_skipped()
    {
        var operations = new MailOperations(_fixture.Storage, _fixture.Operations, new MailActionPlanner());
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        ArchivedMessage message = await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1, PlacementFlagSet.None);

        OperationOutcome outcome = await operations.PerformAsync(new MailAction(MailActionKind.MarkRead), Folder(archive, imported), [message.Thread], OperationSource.User, Token);

        Assert.Equal(new SkippedThread(message.Thread, SkipReason.AccountUnavailable), Assert.Single(outcome.Skipped));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT flags FROM placement"));
    }

    private static MailboxView Folder(AccountId account, FolderId folder) => new(MailboxViewKind.Folder, account, folder);

    private Task<OperationOutcome> PerformAsync(MailAction action, MailboxView view, params ThreadId[] threads) =>
        _operations.PerformAsync(action, view, threads, OperationSource.User, Token).AsTask();

    /// <summary>日誌中沒有任何等待送出、送出中或等待目的地的操作：同步執行者沒有命令可以送出。</summary>
    private void AssertNothingToSend() =>
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination')"));
}
