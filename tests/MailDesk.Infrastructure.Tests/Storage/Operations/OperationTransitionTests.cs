using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 操作的狀態轉換：每一種轉換寫入的已確認狀態與投影、相依操作的取消、同一封郵件的順序、
/// 世代重設與刪除集合讓相關操作失敗，以及操作的帳號歸屬、相依、未結束操作的目標與送出中的搬移的不變條件。
/// </summary>
public sealed class OperationTransitionTests : IDisposable
{
    private static readonly OperationFailure Refused = OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly);

    private readonly MailFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Completing_a_flag_writes_the_confirmed_flag_and_the_outcome_of_every_target()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage first = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage second = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        long operation = await _fixture.AppendAsync(new PlannedOperation(
            account,
            inbox,
            new SetFlagIntent(MailFlagKind.Seen, true),
            [OperationTesting.Target(first.Id, inbox, 1, 5, false), OperationTesting.Target(second.Id, inbox, 1, 6, false)]));

        long skipped = _fixture.Query<long>(
            "SELECT id FROM operation_target WHERE operation_id = @id ORDER BY id", new { id = operation })[1];
        await _fixture.WriteAsync(t => _fixture.Operations.Complete(
            t, operation, new Dictionary<long, TargetOutcome> { [skipped] = TargetOutcome.Skipped }));

        Assert.Equal("done", _fixture.State(operation));
        Assert.Equal(["applied", "skipped"], _fixture.Outcomes(operation));
        Assert.Equal(PlacementFlagSet.Seen, _fixture.Confirmed(inbox, 1, 5));
        Assert.Equal(PlacementFlagSet.None, _fixture.Confirmed(inbox, 1, 6));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_move_binds_the_destination_copy_and_fills_the_operations_that_depend_on_it()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, trash, all, message.Id, 1, 5),
            new PlannedOperation(
                account,
                all,
                new SetLabelIntent(work, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        // 繫結之前相依的操作沒有世代，它的目標也沒有 UID
        Assert.Null(_fixture.Query<long?>("SELECT uid_validity FROM operation WHERE id = @id", new { id = ids[1] }).Single());
        Assert.Null(_fixture.Query<long?>("SELECT uid FROM operation_target WHERE operation_id = @id", new { id = ids[1] }).Single());
        Assert.Equal([all.Value, work.Value], Sorted(_fixture.Collections(message.Thread)));

        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, ids[0]));
        Assert.Equal("awaiting_destination", _fixture.State(ids[0]));

        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, all, 3, 42, PlacementFlagSet.Seen));
        await _fixture.WriteAsync(t => _fixture.Operations.BindMove(t, ids[0], new Dictionary<MessageId, IReadOnlyList<BoundCopy>> { [message.Id] = [new BoundCopy(3, 42)] }));

        Assert.Equal("done", _fixture.State(ids[0]));
        Assert.Equal(["applied"], _fixture.Outcomes(ids[0]));
        Assert.Equal(
            (3L, 42L),
            _fixture.Query<(long, long)>("SELECT result_uid_validity, result_uid FROM operation_target WHERE operation_id = @id", new { id = ids[0] }).Single());
        Assert.Equal(3L, _fixture.Query<long?>("SELECT uid_validity FROM operation WHERE id = @id", new { id = ids[1] }).Single());
        Assert.Equal(42L, _fixture.Query<long?>("SELECT uid FROM operation_target WHERE operation_id = @id", new { id = ids[1] }).Single());
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Two_copies_of_one_message_bind_to_their_own_destination_copies_and_a_dependent_covers_both()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, inbox, 1, 6, PlacementFlagSet.None));
        List<long> ids = await _fixture.AppendBatchAsync(
            new PlannedOperation(
                account,
                inbox,
                new MoveIntent(archive),
                [OperationTesting.Target(message.Id, inbox, 1, 5), OperationTesting.Target(message.Id, inbox, 1, 6)]),
            new PlannedOperation(
                account,
                archive,
                new SetFlagIntent(MailFlagKind.Seen, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, ids[0]));
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, archive, 3, 40, PlacementFlagSet.None));
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, archive, 3, 41, PlacementFlagSet.None));

        // 新副本不依 UID 給出時也依 UID 配對：來源 UID 較小的目標得到目的地 UID 較小的副本
        int bound = await _fixture.WriteAsync(t => _fixture.Operations.BindMove(
            t, ids[0], new Dictionary<MessageId, IReadOnlyList<BoundCopy>> { [message.Id] = [new BoundCopy(3, 41), new BoundCopy(3, 40)] }));

        Assert.Equal(2, bound);
        Assert.Equal(["applied", "applied"], _fixture.Outcomes(ids[0]));
        Assert.Equal(
            [40L, 41L],
            _fixture.Query<long>("SELECT result_uid FROM operation_target WHERE operation_id = @id ORDER BY uid", new { id = ids[0] }));

        // 相依操作的一個目標指搬移產生的每一份副本，繫結後展開成兩個，原本的值相同
        Assert.Equal(3L, _fixture.Query<long?>("SELECT uid_validity FROM operation WHERE id = @id", new { id = ids[1] }).Single());
        Assert.Equal(
            [(40L, 0L), (41L, 0L)],
            _fixture.Query<(long, long)>("SELECT uid, previous FROM operation_target WHERE operation_id = @id ORDER BY uid", new { id = ids[1] }));
        Assert.Equal(PlacementFlagSet.None, _fixture.Confirmed(archive, 3, 40));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_message_that_did_not_appear_in_the_destination_is_skipped_and_its_dependents_are_cancelled()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, trash, all, message.Id, 1, 5),
            new PlannedOperation(
                account,
                all,
                new SetLabelIntent(work, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, ids[0]));
        await _fixture.WriteAsync(t => _fixture.Operations.BindMove(t, ids[0], new Dictionary<MessageId, IReadOnlyList<BoundCopy>>()));

        Assert.Equal("done", _fixture.State(ids[0]));
        Assert.Equal(["skipped"], _fixture.Outcomes(ids[0]));
        Assert.Equal("cancelled", _fixture.State(ids[1]));
        Assert.True(_fixture.Flags(message.Id).Orphan);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Completing_an_expunge_removes_the_target_copies()
    {
        (AccountId account, _, FolderId trash, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.Expunge(account, trash, message.Id, 1, 5));

        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, operation));

        Assert.Null(_fixture.Confirmed(trash, 1, 5));
        Assert.True(_fixture.Flags(message.Id).Orphan);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Failing_an_operation_cancels_the_operations_that_depend_on_it()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, trash, all, message.Id, 1, 5),
            new PlannedOperation(
                account,
                all,
                new SetLabelIntent(work, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, ids[0], Refused));

        Assert.Equal("failed", _fixture.State(ids[0]));
        Assert.Equal("cancelled", _fixture.State(ids[1]));
        Assert.Equal(["failed"], _fixture.Outcomes(ids[0]));

        // 失敗的操作不再套入投影：介面回到已確認狀態
        Assert.Equal([trash.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Cancelling_an_operation_cancels_the_operations_that_depend_on_it()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, trash, all, message.Id, 1, 5),
            new PlannedOperation(
                account,
                all,
                new SetLabelIntent(work, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        Assert.Equal(2, await _fixture.WriteAsync(t => _fixture.Operations.Cancel(t, ids[0]), ChangeOrigin.LocalAction));

        Assert.Equal(["cancelled", "cancelled"], ids.Select(_fixture.State));
        Assert.Equal([trash.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Recording_a_failed_attempt_keeps_the_state_and_delays_the_next_one()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));

        DateTimeOffset next = _fixture.Time.Now.AddMinutes(5);
        await _fixture.WriteAsync(t => _fixture.Operations.RecordAttempt(t, operation, next, Refused), ChangeOrigin.LocalAction);

        Assert.Equal("pending", _fixture.State(operation));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT attempts FROM operation WHERE id = @id", new { id = operation }));
        Assert.Empty(await Runnable(account));

        _fixture.Time.Now = next;
        Assert.Equal([operation], (await Runnable(account)).Select(o => o.Id));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Recording_an_error_keeps_the_attempts_and_the_next_attempt_and_shows_the_last_error()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        OperationFailure offline = OperationFailure.Of(new MailError(MailErrorReason.ConnectionLost, "x"));

        await _fixture.WriteAsync(t => _fixture.Operations.RecordError(t, operation, offline));

        Assert.Equal("pending", _fixture.State(operation));
        Assert.Equal(
            (0L, (long?)null, offline.Category, offline.Reason),
            _fixture.Query<(long, long?, string, string)>(
                "SELECT attempts, next_attempt_at, error_category, error_reason FROM operation WHERE id = @id", new { id = operation }).Single());
        Assert.Equal([operation], (await Runnable(account)).Select(o => o.Id));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Only_the_earliest_unfinished_operation_of_a_message_can_run()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage other = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        long first = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        long second = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, false, true));
        long unrelated = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, other.Id, 1, 6, MailFlagKind.Flagged, true, false));

        Assert.Equal([first, unrelated], (await Runnable(account)).Select(o => o.Id));

        // 失敗的操作同樣擋住同一封郵件之後的操作，直到使用者重試或放棄
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, first, Refused));
        Assert.Equal([unrelated], (await Runnable(account)).Select(o => o.Id));

        await _fixture.WriteAsync(t => _fixture.Operations.Cancel(t, first), ChangeOrigin.LocalAction);
        Assert.Equal([second, unrelated], (await Runnable(account)).Select(o => o.Id));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_operation_waits_until_the_move_it_depends_on_is_done()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, trash, all, message.Id, 1, 5),
            new PlannedOperation(
                account,
                all,
                new SetLabelIntent(work, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));

        Assert.Equal([ids[0]], (await Runnable(account)).Select(o => o.Id));

        // 等待目的地的搬移還沒完成，相依的操作仍然不能執行
        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, ids[0]));
        Assert.Empty(await Runnable(account));

        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, all, 1, 42, PlacementFlagSet.None));
        await _fixture.WriteAsync(t => _fixture.Operations.BindMove(t, ids[0], new Dictionary<MessageId, IReadOnlyList<BoundCopy>> { [message.Id] = [new BoundCopy(1, 42)] }));
        Assert.Equal([ids[1]], (await Runnable(account)).Select(o => o.Id));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_move_that_starts_sending_records_the_destinations_uid_next()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.WriteAsync(t => _fixture.Operations.BeginSending(t, operation)));

        await _fixture.WriteAsync(t => _fixture.Operations.BeginSending(t, operation, destinationUidNext: 40), ChangeOrigin.LocalAction);
        await _fixture.WriteAsync(t => _fixture.Operations.RecordProgress(t, operation, MoveProgress.Copied), ChangeOrigin.LocalAction);

        Assert.Equal("sending", _fixture.State(operation));
        Assert.Equal(40L, _fixture.Scalar<long>("SELECT destination_uid_next FROM operation WHERE id = @id", new { id = operation }));
        Assert.Equal("copied", _fixture.Scalar<string>("SELECT progress FROM operation WHERE id = @id", new { id = operation }));

        List<long> sending = await _fixture.WriteAsync(
            t => _fixture.Operations.ReadSending(t, account).Select(o => o.Id).ToList(), ChangeOrigin.LocalAction);
        Assert.Equal([operation], sending);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Resetting_the_epoch_fails_the_operations_of_the_old_epoch_in_that_folder()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage elsewhere = await _fixture.DeliverAsync(account, archive, TestMail.Message("<b@test>"), uid: 7);
        long stale = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        long sending = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));
        long untouched = await _fixture.AppendAsync(OperationTesting.SetFlag(account, archive, elsewhere.Id, 1, 7, MailFlagKind.Seen, true, false));
        await _fixture.WriteAsync(t => _fixture.Operations.BeginSending(t, sending, destinationUidNext: 40), ChangeOrigin.LocalAction);

        await _fixture.WriteAsync(t => _fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 2));

        Assert.Equal("failed", _fixture.State(stale));
        Assert.Equal("failed", _fixture.State(sending));
        Assert.Equal("pending", _fixture.State(untouched));
        Assert.Equal(
            [OperationReasons.FolderRecreated, OperationReasons.UnknownResultAfterFolderRecreated],
            new[] { stale, sending }.Select(id => _fixture.Scalar<string>("SELECT error_reason FROM operation WHERE id = @id", new { id })));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Deleting_a_collection_fails_the_operations_that_use_it_as_a_folder_destination_or_label()
    {
        (AccountId account, FolderId inbox, _, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long move = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));

        await _fixture.WriteAsync(t => _fixture.Store.DeleteCollection(t, archive));

        Assert.Equal("failed", _fixture.State(move));
        Assert.Equal(nameof(MailErrorReason.FolderMissing), _fixture.Scalar<string>("SELECT error_reason FROM operation WHERE id = @id", new { id = move }));
        Assert.Equal([inbox.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Retrying_a_batch_finds_the_targets_again_in_the_new_epoch_and_cancels_the_ones_that_are_gone()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage kept = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage gone = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);
        long batch = await _fixture.WriteAsync(
            t =>
            {
                long id = _fixture.Operations.CreateBatch(t, "MarkRead", 2, OperationSource.User);
                _fixture.Operations.Append(t, id, new PlannedOperation(
                    account,
                    inbox,
                    new SetFlagIntent(MailFlagKind.Seen, true),
                    [OperationTesting.Target(kept.Id, inbox, 1, 5, false), OperationTesting.Target(gone.Id, inbox, 1, 6, false)]));
                return id;
            },
            ChangeOrigin.LocalAction);
        long operation = _fixture.Query<long>("SELECT id FROM operation WHERE batch_id = @batch", new { batch }).Single();

        // 資料夾被重建：只有一封郵件在新的世代重新出現
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, kept.Id, inbox, 2, 11, PlacementFlagSet.None));
        await _fixture.WriteAsync(t => _fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 2));
        await Checkpoint(inbox, epoch: 2);
        Assert.Equal("failed", _fixture.State(operation));

        List<long> retried = await _fixture.WriteAsync(t => _fixture.Operations.RetryBatch(t, batch).ToList(), ChangeOrigin.LocalAction);

        Assert.Equal([operation], retried);
        Assert.Equal("pending", _fixture.State(operation));
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT uid_validity FROM operation WHERE id = @id", new { id = operation }));
        Assert.Equal(
            [(kept.Id.Value, 11L)],
            _fixture.Query<(long, long)>("SELECT message_id, uid FROM operation_target WHERE operation_id = @id", new { id = operation }));
        Assert.False(_fixture.Flags(kept.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Abandoning_a_batch_cancels_its_failed_operations()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        long batch = _fixture.Scalar<long>("SELECT batch_id FROM operation WHERE id = @id", new { id = operation });
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, operation, Refused));

        Assert.Equal(1, await _fixture.WriteAsync(t => _fixture.Operations.AbandonBatch(t, batch), ChangeOrigin.LocalAction));

        Assert.Equal("cancelled", _fixture.State(operation));
        Assert.True(_fixture.Flags(message.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_operation_only_names_messages_and_collections_of_its_own_account()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        AccountId other = await _fixture.AddAccountAsync("other@example.com");
        FolderId otherInbox = await _fixture.CollectionAsync(other, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage foreign = await _fixture.DeliverAsync(other, otherInbox, TestMail.Message("<b@test>"), uid: 5);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.AppendAsync(
            OperationTesting.SetFlag(account, otherInbox, message.Id, 1, 5, MailFlagKind.Seen, true, false)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, foreign.Id, 1, 5, MailFlagKind.Seen, true, false)));
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation"));
    }

    [Fact]
    public async Task Removing_an_account_deletes_its_operations_and_leaves_the_other_accounts_alone()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        AccountId other = await _fixture.AddAccountAsync("other@example.com");
        FolderId otherInbox = await _fixture.CollectionAsync(other, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage kept = await _fixture.DeliverAsync(other, otherInbox, TestMail.Message("<b@test>"), uid: 5);
        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        long survivor = await _fixture.AppendAsync(OperationTesting.SetFlag(other, otherInbox, kept.Id, 1, 5, MailFlagKind.Seen, true, false));

        await _fixture.WriteAsync(t => _fixture.Store.DeleteAccount(t, account));

        Assert.Equal([survivor], _fixture.Query<long>("SELECT id FROM operation"));
        Assert.Single(_fixture.Query<long>("SELECT id FROM operation_target"));
        Assert.Equal(2, _fixture.Query<long>("SELECT id FROM operation_batch").Count);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Finished_operations_and_the_batches_that_lose_their_last_operation_are_deleted_after_the_retention()
    {
        (AccountId account, FolderId inbox, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long done = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, done));
        long failed = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Flagged, true, false));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, failed, Refused));

        _fixture.Time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(0, await _fixture.WriteAsync(t => _fixture.Operations.PurgeFinished(t, TimeSpan.FromHours(24)), ChangeOrigin.Maintenance));

        _fixture.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await _fixture.WriteAsync(t => _fixture.Operations.PurgeFinished(t, TimeSpan.FromHours(24)), ChangeOrigin.Maintenance));

        // 失敗的操作保留到使用者重試或放棄，它的批次因此也還在
        Assert.Equal([failed], _fixture.Query<long>("SELECT id FROM operation"));
        Assert.Single(_fixture.Query<long>("SELECT id FROM operation_batch"));
        _fixture.AssertConsistent();
    }

    private static long[] Sorted(IEnumerable<long> values) => [.. values.Order()];

    private static IncomingMessage Gmail(string messageId) =>
        TestMail.Message(messageId, providerMessageId: "1", providerThreadId: "1");

    private Task<List<LoggedOperation>> Runnable(AccountId account) =>
        _fixture.WriteAsync(t => _fixture.Operations.ReadRunnable(t, account).ToList(), ChangeOrigin.LocalAction);

    private Task<int> Checkpoint(FolderId folder, long epoch) =>
        _fixture.WriteAsync(
            t => t.Connection.Execute(
                "INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (@folder, @epoch, 100, 1)"
                + " ON CONFLICT (folder_id) DO UPDATE SET uid_validity = excluded.uid_validity",
                new { folder = folder.Value, epoch },
                t.Transaction),
            ChangeOrigin.Sync);

    private async Task<(AccountId Account, FolderId Inbox, FolderId Trash, FolderId Archive)> ImapAsync()
    {
        AccountId account = await _fixture.AddAccountAsync();
        return (
            account,
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox),
            await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive));
    }

    private async Task<(AccountId Account, FolderId All, FolderId Trash, FolderId Work)> GmailAsync()
    {
        AccountId account = await _fixture.AddAccountAsync("gmail@example.com", usesLabels: true);
        return (
            account,
            await _fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All),
            await _fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "Work", CollectionRole.General, CollectionKind.Label));
    }
}
