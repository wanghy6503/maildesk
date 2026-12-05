using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 待寄匣與寄送介面的命令：每個命令以目前狀態為條件轉換，回傳完成、不允許（帶目前的狀態）或不存在；
/// 排程中的寄送立即寄送時取消排程、返回草稿時連同排程刪除，草稿經由參與者回到編輯中。
/// </summary>
public sealed class SubmissionCommandTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Sending_a_scheduled_submission_now_queues_it_and_cancels_its_schedule()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        SubmissionCommandResult result = await _fixture.Service.SendNowAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), result);
        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Equal("cancelled", Assert.Single(await _fixture.SchedulesAsync(sent.Submission)).State);
        Assert.False(await _fixture.FireScheduleAsync(sent.Submission));
    }

    [Fact]
    public async Task A_missed_schedule_is_sent_now_by_the_user_and_not_by_the_schedule()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        Assert.True(await _fixture.FireScheduleAsync(sent.Submission, missed: true));
        Assert.Equal("attention", await _fixture.StateAsync(sent.Submission));

        SubmissionCommandResult result = await _fixture.Service.SendNowAsync(sent.Submission, Token);

        Assert.Equal(SubmissionCommandStatus.Completed, result.Status);
        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Null(await _fixture.ScalarAsync<string?>("SELECT attention_reason FROM submission"));
    }

    [Fact]
    public async Task Returning_to_the_draft_deletes_the_submission_with_its_schedule_and_reopens_the_draft()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        SubmissionCommandResult result = await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, null, sent.Draft), result);
        Assert.Null(await _fixture.StateAsync(sent.Submission));
        Assert.Empty(await _fixture.SchedulesAsync(sent.Submission));
        Assert.Equal(("ReturnToEditing", sent.Draft), _fixture.Drafts.Calls[^1]);
        Assert.Equal("editing", await _fixture.ScalarAsync<string>("SELECT state FROM draft WHERE id = @id", new { id = sent.Draft.Value }));
    }

    [Fact]
    public async Task Returning_to_the_draft_after_an_unknown_outcome_is_allowed()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", "DATA")));

        SubmissionCommandResult result = await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Equal(SubmissionCommandStatus.Completed, result.Status);
        Assert.Equal(sent.Draft, result.Draft);
    }

    [Fact]
    public async Task Returning_to_the_draft_while_submitting_is_not_allowed_and_reports_the_current_state()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);

        SubmissionCommandResult result = await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Submitting), result);
        Assert.False(result.Succeeded);
        Assert.Equal("submitting", await _fixture.StateAsync(sent.Submission));
        Assert.DoesNotContain(_fixture.Drafts.Calls, call => call.Call == "ReturnToEditing");
    }

    [Fact]
    public async Task Rescheduling_a_delayed_send_replaces_its_schedule()
    {
        DateTimeOffset first = SendingFixture.Start.AddHours(3);
        DateTimeOffset second = SendingFixture.Start.AddDays(1);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = first });

        SubmissionCommandResult result = await _fixture.Service.RescheduleAsync(sent.Submission, second, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Scheduled), result);
        Assert.Equal(
            [("cancelled", first.ToUnixTimeMilliseconds()), ("pending", second.ToUnixTimeMilliseconds())],
            await _fixture.SchedulesAsync(sent.Submission));
        Assert.Equal(second, (await _fixture.Outbox.GetAsync(sent.Submission, Token))!.Schedule!.DueAt);
    }

    [Fact]
    public async Task A_countdown_cannot_be_rescheduled()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        SubmissionCommandResult result = await _fixture.Service.RescheduleAsync(sent.Submission, SendingFixture.Start.AddHours(1), Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Scheduled), result);
        Assert.Equal("pending", Assert.Single(await _fixture.SchedulesAsync(sent.Submission)).State);
    }

    [Fact]
    public async Task Rescheduling_into_the_past_is_refused()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddHours(3) });

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await _fixture.Service.RescheduleAsync(sent.Submission, SendingFixture.Start, Token));
    }

    [Fact]
    public async Task Discarding_deletes_the_submission_and_hands_the_draft_back_for_discarding()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(
            sent.Submission,
            new SubmissionPermanentFailure(SubmissionAttentionReason.MessageTooLarge, new SubmissionError("Server", "MessageTooLarge", "552"), [], null));

        SubmissionCommandResult result = await _fixture.Service.DiscardAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, null, sent.Draft), result);
        Assert.Null(await _fixture.StateAsync(sent.Submission));
        Assert.Equal("editing", await _fixture.ScalarAsync<string>("SELECT state FROM draft WHERE id = @id", new { id = sent.Draft.Value }));
    }

    [Fact]
    public async Task Discarding_is_only_for_submissions_that_need_attention()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        Assert.Equal(
            new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued),
            await _fixture.Service.DiscardAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task Confirming_an_unknown_outcome_as_sent_accepts_it()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "TimedOut", null)));

        SubmissionCommandResult result = await _fixture.Service.ConfirmSentAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Accepted), result);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Equal(SentCopyState.Pending, entry.Copy.State);
        Assert.Null(entry.LastError);
        Assert.Equal(("CompleteSent", sent.Draft), _fixture.Drafts.Calls[^1]);
    }

    [Fact]
    public async Task Resending_an_unknown_outcome_queues_the_same_snapshot_and_message_id_again()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        SubmissionTicket first = await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));

        SubmissionCommandResult result = await _fixture.Service.ResendAsync(sent.Submission, Token);
        SubmissionTicket second = await _fixture.StartAsync(sent.Submission);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), result);
        Assert.Equal(first.Content, second.Content);
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(first.Envelope.Recipients, second.Envelope.Recipients);
        Assert.Equal(1, second.Attempt);
    }

    [Fact]
    public async Task A_command_on_a_submission_that_no_longer_exists_reports_not_found()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null), await _fixture.Service.SendNowAsync(sent.Submission, Token));
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null), await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token));
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null), await _fixture.Service.ConfirmSentAsync(new SubmissionId(999), Token));
    }

    [Fact]
    public async Task Sending_is_paused_and_resumed_per_account()
    {
        AccountId account = await _fixture.AddAccountAsync();

        Assert.False(await _fixture.Outbox.IsSendingPausedAsync(account, Token));
        Assert.True(await _fixture.Service.SetSendingPausedAsync(account, paused: true, Token));
        Assert.True(await _fixture.Outbox.IsSendingPausedAsync(account, Token));
        Assert.True(await _fixture.Service.SetSendingPausedAsync(account, paused: false, Token));
        Assert.False(await _fixture.Outbox.IsSendingPausedAsync(account, Token));
        Assert.False(await _fixture.Service.SetSendingPausedAsync(new AccountId(999), paused: true, Token));
        Assert.False(await _fixture.Outbox.IsSendingPausedAsync(new AccountId(999), Token));
    }

    [Fact]
    public async Task Every_command_notifies_the_outbox_after_it_commits()
    {
        // 新增帳號與凍結各通知一次
        using var changes = new ChangeCounter(_fixture.Notifier);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await changes.WaitForCountAsync(2);

        await _fixture.Service.SendNowAsync(sent.Submission, Token);
        await changes.WaitForCountAsync(3);
        await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);
        await changes.WaitForCountAsync(4);

        Assert.Empty(await _fixture.Outbox.ListAsync(Token));
        Assert.Equal(4, changes.Count);
    }

    [Fact]
    public async Task A_command_that_is_not_allowed_changes_nothing_and_does_not_call_the_draft()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        int calls = _fixture.Drafts.Calls.Count;

        Assert.Equal(SubmissionCommandStatus.NotAllowed, (await _fixture.Service.ConfirmSentAsync(sent.Submission, Token)).Status);
        Assert.Equal(SubmissionCommandStatus.NotAllowed, (await _fixture.Service.ResendAsync(sent.Submission, Token)).Status);
        Assert.Equal(SubmissionCommandStatus.NotAllowed, (await _fixture.Service.RetryAsync(sent.Submission, Token)).Status);
        Assert.Equal(SubmissionCommandStatus.NotAllowed, (await _fixture.Service.SendNowAsync(sent.Submission, Token)).Status);

        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Equal(calls, _fixture.Drafts.Calls.Count);
    }

    [Fact]
    public async Task Returning_to_the_draft_needs_the_draft_of_the_submission()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE submission SET draft_id = NULL", transaction: t.Transaction));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token));

        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
    }
}
