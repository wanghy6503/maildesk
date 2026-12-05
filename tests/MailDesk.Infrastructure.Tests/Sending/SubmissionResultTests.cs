using Dapper;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 寫入提交的結果與時間推移：暫時性失敗在 1、5、15、60 分鐘後重試、第 5 次改為需要處理，沒有網路與驗證被拒不計次；
/// 永久失敗記下原因與被拒的收件者；結果不明等待使用者而且不再開始；只有提交中的寄送接受結果。
/// </summary>
public sealed class SubmissionResultTests : IDisposable
{
    private static readonly SubmissionError Unreachable = new("Network", "Unreachable", "CONNECT ConnectionRefused");

    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Temporary_failures_are_retried_after_one_five_fifteen_and_sixty_minutes_and_the_fifth_needs_attention()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        int[] minutes = [1, 5, 15, 60];

        for (int attempt = 1; attempt <= SubmissionRules.MaxAttempts; attempt++)
        {
            SubmissionTicket ticket = await _fixture.StartAsync(sent.Submission);
            Assert.Equal(attempt, ticket.Attempt);

            SubmissionCommandResult result = await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionRetryableFailure(Unreachable));

            if (attempt == SubmissionRules.MaxAttempts)
            {
                Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.NeedsAttention), result);
                break;
            }

            Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), result);
            DateTimeOffset due = _fixture.Time.Now + TimeSpan.FromMinutes(minutes[attempt - 1]);
            OutboxEntry waiting = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
            Assert.Equal(due, waiting.NextAttemptAt);
            Assert.Equal(attempt, waiting.Attempts);
            Assert.Equal(Unreachable, waiting.LastError);

            // 時間未到之前不能開始，寄送工作者得知之後最早可以開始的時間
            _fixture.Time.Advance(TimeSpan.FromMinutes(minutes[attempt - 1]) - TimeSpan.FromSeconds(1));
            Assert.Equal(new SubmissionNotStartable(SubmissionState.Queued), await _fixture.Service.BeginAsync(sent.Submission, Token));
            StartableSubmissions queue = await _fixture.Service.ReadStartableAsync(sent.Account, Token);
            Assert.Empty(queue.Ready);
            Assert.Equal(due, queue.NextAttemptAt);

            _fixture.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal([sent.Submission], (await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
        }

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.TooManyTemporaryFailures, entry.AttentionReason);
        Assert.Equal(SubmissionRules.MaxAttempts, entry.Attempts);
        Assert.Null(entry.NextAttemptAt);
        Assert.Equal(Unreachable, entry.LastError);
    }

    [Fact]
    public async Task Retrying_after_too_many_failures_starts_counting_again()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE submission SET attempts = 4", transaction: t.Transaction));
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionRetryableFailure(Unreachable));

        await _fixture.Service.RetryAsync(sent.Submission, Token);
        SubmissionTicket ticket = await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionRetryableFailure(Unreachable));

        Assert.Equal(1, ticket.Attempt);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal(1, entry.Attempts);
        Assert.Equal(_fixture.Time.Now + TimeSpan.FromMinutes(1), entry.NextAttemptAt);
    }

    [Fact]
    public async Task Without_a_network_the_attempt_is_not_counted_and_not_delayed()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE submission SET attempts = 4", transaction: t.Transaction));

        for (int round = 0; round < 3; round++)
        {
            await _fixture.StartAsync(sent.Submission);
            await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionRetryableFailure(Unreachable, NetworkUnavailable: true));
        }

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal(4, entry.Attempts);
        Assert.Null(entry.NextAttemptAt);
        Assert.Equal([sent.Submission], (await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
    }

    [Fact]
    public async Task Rejected_authentication_returns_to_queued_without_counting_and_leaves_blocking_to_the_account_state()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        var rejected = new SubmissionError("Authentication", "CredentialRejected", "AUTH 535");
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE submission SET attempts = 4", transaction: t.Transaction));
        await _fixture.StartAsync(sent.Submission);

        SubmissionCommandResult result = await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAuthenticationFailure(rejected));

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), result);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(4, entry.Attempts);
        Assert.Null(entry.NextAttemptAt);
        Assert.Equal(rejected, entry.LastError);
    }

    [Fact]
    public async Task A_permanent_failure_needs_attention_with_the_reason_code_rejected_recipients_and_response()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        RejectedRecipient[] rejected =
        [
            new("bob@example.org", "550 5.1.1", "5.1.1 <bob@example.org>: Recipient address rejected"),
            new("carol@example.net", "553", null),
        ];

        SubmissionCommandResult result = await _fixture.Service.RecordResultAsync(
            sent.Submission,
            new SubmissionPermanentFailure(
                SubmissionAttentionReason.RecipientsRejected,
                new SubmissionError("Server", "RecipientRejected", "RCPT 550 5.1.1"),
                rejected,
                "550 5.1.1 Recipient address rejected"));

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.NeedsAttention), result);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionAttentionReason.RecipientsRejected, entry.AttentionReason);
        Assert.Equal(new SubmissionError("Server", "RecipientRejected", "RCPT 550 5.1.1"), entry.LastError);
        Assert.Equal(rejected, entry.RejectedRecipients);
        Assert.Equal("550 5.1.1 Recipient address rejected", entry.ServerResponse);
        Assert.Equal([SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard], entry.Actions);
    }

    [Fact]
    public async Task A_permanent_failure_must_carry_a_server_rejection_reason()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);

        await Assert.ThrowsAsync<ArgumentException>(async () => await _fixture.Service.RecordResultAsync(
            sent.Submission,
            new SubmissionPermanentFailure(SubmissionAttentionReason.SenderDeleted, Unreachable, [], null)));

        Assert.Equal("submitting", await _fixture.StateAsync(sent.Submission));
    }

    [Fact]
    public async Task An_unknown_outcome_waits_for_the_user_and_is_never_started_again()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        var lost = new SubmissionError("Network", "ConnectionLost", "DATA disconnected");

        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(lost));
        _fixture.Time.Advance(TimeSpan.FromDays(2));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(lost, entry.LastError);
        Assert.Equal([SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft], entry.Actions);
        StartableSubmissions queue = await _fixture.Service.ReadStartableAsync(sent.Account, Token);
        Assert.Empty(queue.Ready);
        Assert.Null(queue.NextAttemptAt);
        Assert.Equal(new SubmissionNotStartable(SubmissionState.OutcomeUnknown), await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task A_result_for_a_submission_that_is_not_submitting_is_not_recorded()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        SubmissionCommandResult result = await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted("250 OK"));

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued), result);
        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Equal(
            new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null),
            await _fixture.Service.RecordResultAsync(new SubmissionId(999), new SubmissionAccepted(null)));
    }
}
