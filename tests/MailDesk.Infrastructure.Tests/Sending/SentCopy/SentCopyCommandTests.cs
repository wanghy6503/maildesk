using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending.SentCopy;

/// <summary>
/// 待寄匣的核對與重試副本：只記下要求、以目前的狀態為條件；核對的進度出現在待寄匣，離開結果待確認時清除；
/// 兩個命令都不改變提交的狀態，也不讓寄送回到待送出。
/// </summary>
public sealed class SentCopyCommandTests : IDisposable
{
    private readonly SendingFixture _fixture = new();
    private readonly SentCopyStore _store;
    private readonly SentCopyCommands _commands;

    public SentCopyCommandTests()
    {
        _store = new SentCopyStore(_fixture.Notifier, _fixture.Time, NullLogger<SentCopyStore>.Instance);
        _commands = new SentCopyCommands(_fixture.Writer, _store);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Reconciling_an_unknown_outcome_records_the_request_and_the_outbox_shows_it()
    {
        SubmissionId submission = await UnknownAsync();
        using var changes = new ChangeCounter(_fixture.Notifier);

        SubmissionCommandResult result = await _commands.ReconcileAsync(submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.OutcomeUnknown), result);
        await changes.WaitForCountAsync(1);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(new SubmissionReconciliation(ReconciliationState.Requested, null), entry.Reconciliation);
        AccountId account = entry.Account;
        Assert.Equal(
            [new ReconcileRequest(submission, "abcdefghijklmnopqrstuvwxyz@example.com")],
            await _fixture.Reader.ReadAsync((connection, transaction) => SentCopyStore.ReadReconcileRequests(connection, transaction, account), Token));
    }

    [Fact]
    public async Task A_reconciliation_that_finds_nothing_keeps_the_outcome_unknown_and_says_when_it_looked()
    {
        SubmissionId submission = await UnknownAsync();
        await _commands.ReconcileAsync(submission, Token);
        _fixture.Time.Advance(TimeSpan.FromMinutes(2));

        Assert.True(await _fixture.WriteAsync(t => _store.RecordNotFound(t, submission)));
        Assert.False(await _fixture.WriteAsync(t => _store.RecordNotFound(t, submission)));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(new SubmissionReconciliation(ReconciliationState.NotFound, _fixture.Time.Now), entry.Reconciliation);
        Assert.Equal([SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft], entry.Actions);

        // 再要求一次取代上一次的結果
        await _commands.ReconcileAsync(submission, Token);
        Assert.Equal(new SubmissionReconciliation(ReconciliationState.Requested, null), (await _fixture.Outbox.GetAsync(submission, Token))!.Reconciliation);
    }

    [Fact]
    public async Task Leaving_the_unknown_outcome_clears_the_reconciliation()
    {
        SubmissionId resent = await UnknownAsync();
        await _commands.ReconcileAsync(resent, Token);
        await _fixture.WriteAsync(t => _store.RecordNotFound(t, resent));

        await _fixture.Service.ResendAsync(resent, Token);

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(resent, Token))!;
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Null(entry.Reconciliation);

        SubmissionId confirmed = await UnknownAsync();
        await _commands.ReconcileAsync(confirmed, Token);
        await _fixture.Service.ConfirmSentAsync(confirmed, Token);
        Assert.Null((await _fixture.Outbox.GetAsync(confirmed, Token))!.Reconciliation);
    }

    [Fact]
    public async Task A_found_copy_accepts_the_reconciled_submission_and_completes_its_sent_copy()
    {
        SubmissionId submission = await UnknownAsync();
        AccountId account = new(await _fixture.ScalarAsync<long>("SELECT account_id FROM submission"));
        FolderId sent = await _fixture.WriteAsync(t => _fixture.Mail.UpsertCollection(t, account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent));
        await _commands.ReconcileAsync(submission, Token);

        await _fixture.Service.CompleteWithFoundCopyAsync(submission, new FoundSentCopy(sent, 3, 8), Token);

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Equal(SentCopyState.Done, entry.Copy.State);
        Assert.Null(entry.Reconciliation);
        Assert.Empty(await _fixture.Reader.ReadAsync((connection, transaction) => SentCopyStore.ReadReconcileRequests(connection, transaction, account), Token));
    }

    [Fact]
    public async Task Only_an_unknown_outcome_can_be_reconciled()
    {
        SendingFixture.Sent queued = await _fixture.SubmitAsync();

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued), await _commands.ReconcileAsync(queued.Submission, Token));
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null), await _commands.ReconcileAsync(new SubmissionId(999), Token));
        Assert.Null(await _fixture.ScalarAsync<string?>("SELECT reconcile_state FROM submission"));
    }

    [Fact]
    public async Task Retrying_a_failed_copy_returns_it_to_waiting_and_leaves_the_submission_accepted()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Accepted), await _commands.RetryCopyAsync(sent.Submission, Token));
        await _fixture.WriteAsync(t => _store.RecordCannotSave(t, sent.Submission, SentCopyState.Pending, new SubmissionError(null, SentCopyReasons.NoSentFolder, null)));

        SubmissionCommandResult result = await _commands.RetryCopyAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Accepted), result);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.Pending, null), entry.Copy);
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Empty(entry.Actions);
        (long attempts, long? next) = (await _fixture.QueryAsync<(long, long?)>("SELECT copy_attempts, copy_next_attempt_at FROM submission")).Single();
        Assert.Equal((0L, (long?)null), (attempts, next));
    }

    [Fact]
    public async Task A_copy_the_server_saves_cannot_be_retried()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(provider: AccountProvider.Gmail);
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Accepted), await _commands.RetryCopyAsync(sent.Submission, Token));
        Assert.Equal("not_needed", await _fixture.ScalarAsync<string>("SELECT copy_state FROM submission"));
    }

    /// <summary>一筆內容開始傳送之後失去回覆、結果待確認的寄送。</summary>
    private async Task<SubmissionId> UnknownAsync()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));
        return sent.Submission;
    }
}
