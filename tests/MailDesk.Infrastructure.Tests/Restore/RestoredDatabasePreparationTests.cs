using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Tests.Sending;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 還原的資料庫的準備：暫停與來源寫入同一個交易；排程中、待送出、提交中的寄送改為需要處理（還原）並取消排程；
/// 結果待確認、其他原因的需要處理與已接受不變；等待評估的規則紀錄移除；任何一步失敗時整個資料庫不變。
/// </summary>
public sealed class RestoredDatabasePreparationTests : IDisposable
{
    private static readonly SubmissionError Unreachable = new("Network", "Unreachable", null);

    private readonly RestoreFixture _fixture = new();

    private SendingFixture Sending => _fixture.Sending;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Every_unsent_submission_needs_attention_because_of_the_restore_and_its_schedule_is_cancelled()
    {
        SendingFixture.Sent countdown = await Sending.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(10) });
        SendingFixture.Sent delayed = await Sending.SubmitAsync(request => request with { SendAt = _fixture.Time.Now.AddHours(2) });
        SendingFixture.Sent queued = await Sending.SubmitAsync();
        SendingFixture.Sent retrying = await Sending.SubmitAsync();
        await Sending.StartAsync(retrying.Submission);
        await Sending.Service.RecordResultAsync(retrying.Submission, new SubmissionRetryableFailure(Unreachable));
        SendingFixture.Sent submitting = await Sending.SubmitAsync();
        await Sending.StartAsync(submitting.Submission);
        Assert.NotNull((await _fixture.SubmissionAsync(retrying.Submission)).NextAttemptAt);

        _fixture.Apply();

        foreach (SendingFixture.Sent sent in (SendingFixture.Sent[])[countdown, delayed, queued, retrying, submitting])
        {
            Assert.Equal(("attention", "restored", (long?)null), await _fixture.SubmissionAsync(sent.Submission));
        }

        Assert.Equal([("cancelled", countdown.Submission)], await SchedulesAsync(countdown.Submission));
        Assert.Equal([("cancelled", delayed.Submission)], await SchedulesAsync(delayed.Submission));
        Assert.Empty(await _fixture.QueryAsync<long>("SELECT id FROM schedule WHERE state = 'pending'"));
    }

    [Fact]
    public async Task An_unknown_outcome_other_attention_and_accepted_submissions_are_left_as_they_were()
    {
        SendingFixture.Sent unknown = await Sending.SubmitAsync();
        await Sending.StartAsync(unknown.Submission);
        await Sending.Service.RecordResultAsync(unknown.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));
        SendingFixture.Sent rejected = await Sending.SubmitAsync();
        await Sending.StartAsync(rejected.Submission);
        await Sending.Service.RecordResultAsync(
            rejected.Submission,
            new SubmissionPermanentFailure(SubmissionAttentionReason.RecipientsRejected, new SubmissionError("Command", "RcptTo", "550 5.1.1"), [], null));
        SendingFixture.Sent accepted = await Sending.SubmitAsync();
        await Sending.StartAsync(accepted.Submission);
        await Sending.Service.RecordResultAsync(accepted.Submission, new SubmissionAccepted("250 OK"));

        _fixture.Apply();

        Assert.Equal(("unknown", (string?)null, (long?)null), await _fixture.SubmissionAsync(unknown.Submission));
        Assert.Equal(("attention", "recipients_rejected", (long?)null), await _fixture.SubmissionAsync(rejected.Submission));
        Assert.Equal(("accepted", (string?)null, (long?)null), await _fixture.SubmissionAsync(accepted.Submission));
    }

    [Fact]
    public async Task The_hold_and_the_origin_are_written_and_read_back_as_held()
    {
        DateTimeOffset restoredAt = new(2026, 12, 1, 10, 30, 15, 123, TimeSpan.Zero);
        var origin = new RestoreOrigin(new DateTimeOffset(2026, 11, 29, 23, 59, 58, 7, TimeSpan.Zero), BackupScope.FullSnapshot, "2.0.0-beta");

        _fixture.Apply(origin, restoredAt);

        Assert.Equal(
            (origin.BackupCreatedAt.ToUnixTimeMilliseconds(), "full_snapshot", "2.0.0-beta", restoredAt.ToUnixTimeMilliseconds(), (long?)null),
            await _fixture.HoldRowAsync());
        RestoreHoldState state = _fixture.LoadHold().State;
        Assert.Equal(new RestoreHoldState(true, origin, restoredAt, null), state);
    }

    [Fact]
    public async Task A_backup_of_a_restored_and_released_profile_is_held_again_with_the_new_origin()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        await _fixture.ExecuteAsync("UPDATE restore_hold SET released_at = @at", new { at = _fixture.Time.Now.AddHours(1).ToUnixTimeMilliseconds() });
        var newer = new RestoreOrigin(_fixture.Time.Now.AddDays(1), BackupScope.UserData, "1.3.0");

        _fixture.Apply(newer, _fixture.Time.Now.AddDays(2));

        (long Created, string Scope, string Version, long Restored, long? Released)? row = await _fixture.HoldRowAsync();
        Assert.Equal(newer.BackupCreatedAt.ToUnixTimeMilliseconds(), row?.Created);
        Assert.Equal("1.3.0", row?.Version);
        Assert.Null(row?.Released);
    }

    [Fact]
    public async Task Messages_waiting_for_the_rules_before_the_backup_are_no_longer_new_arrivals_and_evaluated_ones_stay()
    {
        AccountId account = await Sending.AddAccountAsync();
        (MessageId waiting, _, _) = await _fixture.InboxMessageAsync(account, "<waiting@example.com>", uid: 1);
        (MessageId evaluated, _, _) = await _fixture.InboxMessageAsync(account, "<evaluated@example.com>", uid: 2);
        await _fixture.ExecuteAsync(
            """
            INSERT INTO rule_evaluation (message_id, account_id, state, arrived_at, awaiting_body) VALUES (@waiting, @account, 'pending', 1, 1);
            INSERT INTO rule_evaluation (message_id, account_id, state, arrived_at, rules_version, matched_rules, evaluated_at)
            VALUES (@evaluated, @account, 'evaluated', 1, 0, '[]', 2);
            """,
            new { waiting = waiting.Value, evaluated = evaluated.Value, account = account.Value });

        _fixture.Apply();

        Assert.Equal([evaluated.Value], await _fixture.QueryAsync<long>("SELECT message_id FROM rule_evaluation"));
    }

    [Fact]
    public async Task A_failure_in_the_middle_rolls_back_everything_so_the_database_is_unchanged()
    {
        SendingFixture.Sent queued = await Sending.SubmitAsync();
        SendingFixture.Sent delayed = await Sending.SubmitAsync(request => request with { SendAt = _fixture.Time.Now.AddHours(2) });
        AccountId account = await Sending.AddAccountAsync();
        (MessageId waiting, _, _) = await _fixture.InboxMessageAsync(account, "<waiting@example.com>");
        await _fixture.ExecuteAsync(
            "INSERT INTO rule_evaluation (message_id, account_id, state, arrived_at) VALUES (@waiting, @account, 'pending', 1)",
            new { waiting = waiting.Value, account = account.Value });

        // 取消排程這一步失敗：之前已寫入的暫停與已改為需要處理的寄送都要一起復原
        await _fixture.ExecuteAsync(
            """
            CREATE TRIGGER fail_schedule_cancel BEFORE UPDATE OF state ON schedule
            BEGIN SELECT RAISE(ABORT, 'schedule update fails on purpose'); END;
            """);

        Assert.Throws<SqliteException>(() => _fixture.Apply());

        Assert.Null(await _fixture.HoldRowAsync());
        Assert.Equal(("queued", (string?)null, (long?)null), await _fixture.SubmissionAsync(queued.Submission));
        Assert.Equal("scheduled", (await _fixture.SubmissionAsync(delayed.Submission)).State);
        Assert.Equal([("pending", delayed.Submission)], await SchedulesAsync(delayed.Submission));
        Assert.Equal([waiting.Value], await _fixture.QueryAsync<long>("SELECT message_id FROM rule_evaluation WHERE state = 'pending'"));
    }

    [Fact]
    public async Task A_database_that_was_not_migrated_to_the_current_version_is_rejected_without_changes()
    {
        await _fixture.ExecuteAsync("DROP TABLE restore_hold");
        SendingFixture.Sent queued = await Sending.SubmitAsync();

        Assert.Throws<SqliteException>(() => _fixture.Apply());

        Assert.Equal(("queued", (string?)null, (long?)null), await _fixture.SubmissionAsync(queued.Submission));
    }

    [Fact]
    public async Task A_restored_submission_offers_sending_now_choosing_a_time_returning_to_the_draft_and_discarding()
    {
        SendingFixture.Sent queued = await Sending.SubmitAsync();

        _fixture.Apply();

        OutboxEntry entry = Assert.IsType<OutboxEntry>(await Sending.Outbox.GetAsync(queued.Submission, TestContext.Current.CancellationToken));
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.Restored, entry.AttentionReason);
        Assert.Equal([SubmissionAction.SendNow, SubmissionAction.Reschedule, SubmissionAction.ReturnToDraft, SubmissionAction.Discard], entry.Actions);
    }

    [Fact]
    public async Task Sending_a_restored_submission_now_queues_it_again()
    {
        SendingFixture.Sent submitting = await Sending.SubmitAsync();
        await Sending.StartAsync(submitting.Submission);
        _fixture.Apply();

        SubmissionCommandResult result = await Sending.Service.SendNowAsync(submitting.Submission, TestContext.Current.CancellationToken);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), result);
        Assert.Equal(("queued", (string?)null, (long?)null), await _fixture.SubmissionAsync(submitting.Submission));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT attempts FROM submission WHERE id = @id", new { id = submitting.Submission.Value }));
    }

    [Fact]
    public async Task Choosing_a_time_for_a_restored_submission_makes_it_a_delayed_send_with_one_pending_schedule()
    {
        SendingFixture.Sent countdown = await Sending.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(10) });
        _fixture.Apply();
        DateTimeOffset sendAt = _fixture.Time.Now.AddHours(5);

        SubmissionCommandResult result = await Sending.Service.RescheduleAsync(countdown.Submission, sendAt, TestContext.Current.CancellationToken);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Scheduled), result);
        OutboxEntry entry = Assert.IsType<OutboxEntry>(await Sending.Outbox.GetAsync(countdown.Submission, TestContext.Current.CancellationToken));
        Assert.Equal(SubmissionState.Scheduled, entry.State);
        Assert.Null(entry.AttentionReason);
        Assert.Equal(new SubmissionSchedule(sendAt, IsDelayed: true), entry.Schedule);
        Assert.Equal(
            [("cancelled", countdown.Submission), ("pending", countdown.Submission)],
            await SchedulesAsync(countdown.Submission));
    }

    [Fact]
    public async Task A_restored_submission_is_never_retried_and_never_started_by_the_sending_worker()
    {
        SendingFixture.Sent queued = await Sending.SubmitAsync();
        _fixture.Apply();

        SubmissionCommandResult retry = await Sending.Service.RetryAsync(queued.Submission, TestContext.Current.CancellationToken);
        SubmissionStart start = await Sending.Service.BeginAsync(queued.Submission, TestContext.Current.CancellationToken);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.NeedsAttention), retry);
        Assert.Equal(new SubmissionNotStartable(SubmissionState.NeedsAttention), start);
        Assert.Empty((await Sending.Service.ReadStartableAsync(queued.Account, TestContext.Current.CancellationToken)).Ready);
    }

    /// <summary>寄送排程的 (狀態, 擁有者)，依建立的順序。</summary>
    private async Task<List<(string State, SubmissionId Owner)>> SchedulesAsync(SubmissionId submission) =>
        [.. (await _fixture.QueryAsync<(string, long)>(
                "SELECT state, owner_id FROM schedule WHERE kind = 'send' AND owner_id = @id ORDER BY id",
                new { id = submission.Value }))
            .Select(row => (row.Item1, new SubmissionId(row.Item2)))];
}
