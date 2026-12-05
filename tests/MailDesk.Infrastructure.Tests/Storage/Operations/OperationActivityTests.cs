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
/// 活動明細、需要處理與狀態列讀到的內容：哪些批次在列表中、每一列的狀態、最後一次的錯誤、
/// 重試是否可用與受影響的討論串，以及重試與放棄的效果。
/// </summary>
public sealed class OperationActivityTests : IDisposable
{
    private static readonly OperationFailure ReadOnly = OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly);
    private static readonly OperationFailure NotSupported = OperationFailure.Of(MailErrorCategory.Data, OperationReasons.NotSupported);
    private static readonly OperationFailure Lost = OperationFailure.Of(new MailError(MailErrorReason.ConnectionLost));

    private readonly MailFixture _fixture = new();
    private readonly OperationActivity _activity;

    public OperationActivityTests() => _activity = new OperationActivity(
        _fixture.Storage,
        new StorageOperationReader(_fixture.Storage),
        _fixture.Operations,
        _fixture.Storage,
        NullLogger<OperationActivity>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _activity.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Unfinished_and_failed_batches_are_listed_and_finished_ones_are_not()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);

        long pending = await _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false),
            action: nameof(MailActionKind.MarkRead));
        ActivityBatch open = Assert.Single(await _activity.GetBatchesAsync(Token));
        Assert.Equal(nameof(MailActionKind.MarkRead), open.Action);
        Assert.Equal(account, open.Account);
        Assert.Equal(ActivityBatchState.Pending, open.State);
        Assert.Null(open.LastError);
        Assert.False(open.CanRetry);
        Assert.Equal([message.Thread], open.Threads);
        Assert.Equal(1, await _activity.CountUnfinishedAsync(account, Token));

        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, pending));
        Assert.Empty(await _activity.GetBatchesAsync(Token));
        Assert.Equal(0, await _activity.CountUnfinishedAsync(account, Token));

        long cancelled = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Flagged, true, false));
        await _fixture.WriteAsync(t => _fixture.Operations.Cancel(t, cancelled));
        Assert.Empty(await _activity.GetBatchesAsync(Token));
    }

    [Fact]
    public async Task A_batch_that_spans_two_accounts_is_one_row_for_each_of_them()
    {
        (AccountId first, FolderId firstInbox, _) = await ImapAsync();
        (AccountId second, FolderId secondInbox, _) = await ImapAsync("other@example.org");
        StoredMessage here = await _fixture.DeliverAsync(first, firstInbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage there = await _fixture.DeliverAsync(second, secondInbox, TestMail.Message("<b@test>"), uid: 7);

        long batch = await _fixture.WriteAsync(
            t =>
            {
                long id = _fixture.Operations.CreateBatch(t, nameof(MailActionKind.Archive), 2, OperationSource.User);
                _fixture.Operations.Append(t, id, OperationTesting.SetFlag(first, firstInbox, here.Id, 1, 5, MailFlagKind.Seen, true, false));
                _fixture.Operations.Append(t, id, OperationTesting.SetFlag(second, secondInbox, there.Id, 1, 7, MailFlagKind.Seen, true, false));
                return id;
            },
            ChangeOrigin.LocalAction);

        IReadOnlyList<ActivityBatch> rows = await _activity.GetBatchesAsync(Token);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(batch, row.Batch));

        // 討論串數是整個批次的，每一列的討論串只有那個帳號的
        Assert.All(rows, row => Assert.Equal(2, row.ThreadCount));
        Assert.Equal([first, second], rows.Select(row => row.Account));
        Assert.Equal([[here.Thread], [there.Thread]], rows.Select(row => row.Threads));
    }

    [Fact]
    public async Task A_failed_operation_makes_its_row_failed_and_carries_the_reason_it_failed()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));

        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, operation, ReadOnly));

        ActivityBatch row = Assert.Single(await _activity.GetBatchesAsync(Token));
        Assert.Equal(ActivityBatchState.Failed, row.State);
        Assert.Equal(new ActivityError(nameof(MailErrorCategory.Data), OperationReasons.FolderReadOnly, null), row.LastError);
        Assert.True(row.CanRetry);

        // 失敗的操作不再是「尚未結束」，狀態列不把它算進等待送出
        Assert.Equal(0, await _activity.CountUnfinishedAsync(account, Token));
    }

    [Fact]
    public async Task A_pending_operation_shows_the_reason_it_has_not_been_sent_yet()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));

        await _fixture.WriteAsync(t => _fixture.Operations.RecordError(t, operation, Lost));

        ActivityBatch row = Assert.Single(await _activity.GetBatchesAsync(Token));
        Assert.Equal(ActivityBatchState.Pending, row.State);
        Assert.Equal(new ActivityError(nameof(MailErrorCategory.Network), nameof(MailErrorReason.ConnectionLost), null), row.LastError);
        Assert.False(row.CanRetry);
        Assert.Equal(1, await _activity.CountUnfinishedAsync(account, Token));
    }

    [Fact]
    public async Task Retrying_is_not_offered_when_the_destination_is_gone_or_the_server_does_not_support_the_command()
    {
        (AccountId account, FolderId inbox, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long move = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, move, NotSupported));

        Assert.False(Assert.Single(await _activity.GetBatchesAsync(Token)).CanRetry);

        long other = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, other, ReadOnly));
        await _fixture.WriteAsync(t => _fixture.Store.DeleteCollection(t, archive));

        IReadOnlyList<ActivityBatch> rows = await _activity.GetBatchesAsync(Token);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.False(row.CanRetry));
    }

    [Fact]
    public async Task The_reading_pane_finds_the_failed_batches_of_the_thread_it_shows()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage shown = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage other = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@test>"), uid: 6);

        long failed = await _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, shown.Id, 1, 5, MailFlagKind.Seen, true, false),
            action: nameof(MailActionKind.MarkRead));
        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, other.Id, 1, 6, MailFlagKind.Seen, true, false));
        Assert.Empty(await _activity.GetFailedBatchesAsync(shown.Thread, Token));

        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, failed, ReadOnly));

        ActivityBatch row = Assert.Single(await _activity.GetFailedBatchesAsync(shown.Thread, Token));
        Assert.Equal(ActivityBatchState.Failed, row.State);
        Assert.Equal(nameof(MailActionKind.MarkRead), row.Action);
        Assert.Empty(await _activity.GetFailedBatchesAsync(other.Thread, Token));
    }

    [Fact]
    public async Task Retrying_a_batch_puts_its_failed_operations_back_in_the_queue_and_clears_the_error()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, operation, ReadOnly));
        long batch = Assert.Single(await _activity.GetBatchesAsync(Token)).Batch;

        await _activity.RetryAsync(batch, Token);

        ActivityBatch row = Assert.Single(await _activity.GetBatchesAsync(Token));
        Assert.Equal(ActivityBatchState.Pending, row.State);
        Assert.Null(row.LastError);
        Assert.Equal("pending", _fixture.State(operation));
        Assert.Equal(ChangeOrigin.LocalAction, _fixture.LastChanges.Origin);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Abandoning_a_batch_cancels_it_with_everything_that_depends_on_it_and_the_projection_goes_back()
    {
        (AccountId account, FolderId inbox, FolderId archive) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        List<long> ids = await _fixture.AppendBatchAsync(
            OperationTesting.Move(account, inbox, archive, message.Id, 1, 5),
            new PlannedOperation(
                account,
                archive,
                new SetFlagIntent(MailFlagKind.Seen, true),
                [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]));
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, ids[0], ReadOnly));
        long batch = Assert.Single(await _activity.GetBatchesAsync(Token)).Batch;

        await _activity.AbandonAsync(batch, Token);

        Assert.Empty(await _activity.GetBatchesAsync(Token));
        Assert.Equal(["cancelled", "cancelled"], ids.Select(_fixture.State));
        Assert.Equal([inbox.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task The_change_event_is_raised_when_a_commit_touches_messages()
    {
        (AccountId account, FolderId inbox, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        int raised = 0;
        _activity.Changed += (_, _) => raised++;

        long operation = await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false));
        Assert.True(raised > 0);

        int afterCreate = raised;
        await _fixture.WriteAsync(t => _fixture.Operations.Fail(t, operation, ReadOnly));
        Assert.True(raised > afterCreate);

        int afterFailure = raised;
        await _activity.RetryAsync(Assert.Single(await _activity.GetBatchesAsync(Token)).Batch, Token);
        Assert.True(raised > afterFailure);
    }

    private async Task<(AccountId Account, FolderId Inbox, FolderId Archive)> ImapAsync(string address = "me@example.com")
    {
        AccountId account = await _fixture.AddAccountAsync(address);
        return (
            account,
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox),
            await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive));
    }
}
