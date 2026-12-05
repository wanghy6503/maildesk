using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 開始提交與提交前檢查：排程之後刪除身分、停用帳號、改變寄件設定或身分時，開始提交改為需要處理並帶正確的原因，
/// 不改用其他身分；重試在設定改變時採用目前的版本，寄件者被刪除時不能重試；可以開始提交的條件（暫停、同一帳號一次一筆）。
/// </summary>
public sealed class SubmissionPreflightTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Starting_hands_over_the_frozen_snapshot_envelope_and_account()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        SubmissionTicket ticket = await _fixture.StartAsync(sent.Submission);

        Assert.Equal(sent.Submission, ticket.Id);
        Assert.Equal(sent.Account, ticket.Account);
        Assert.Equal(sent.Identity, ticket.Identity);
        Assert.Equal(SendingFixture.Snapshot, ticket.Content);
        Assert.Equal(1234L, ticket.Size);
        Assert.Equal("me@example.com", ticket.Envelope.From);
        Assert.Equal(["bob@example.org", "carol@example.net"], ticket.Envelope.Recipients);
        Assert.Equal("abcdefghijklmnopqrstuvwxyz@example.com", ticket.MessageId);
        Assert.Equal(1, ticket.Attempt);
        Assert.Equal("submitting", await _fixture.StateAsync(sent.Submission));
    }

    [Fact]
    public async Task A_sender_deleted_after_scheduling_needs_attention_and_no_other_identity_is_used()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId alias = await _fixture.AddIdentityAsync(account, "alias@example.com");
        DraftId draft = await _fixture.AddDraftAsync(account, alias);
        SubmissionId submission = await _fixture.CreateAsync(SendingFixture.Request(account, alias, draft) with
        {
            Envelope = new SubmissionEnvelope("alias@example.com", ["bob@example.org"]),
            Countdown = TimeSpan.FromSeconds(5),
        });
        await _fixture.WriteAsync(t => t.Connection.Execute("DELETE FROM identity WHERE id = @id", new { id = alias.Value }, t.Transaction));
        Assert.True(await _fixture.FireScheduleAsync(submission));

        SubmissionStart start = await _fixture.Service.BeginAsync(submission, Token);

        Assert.Equal(new SubmissionBlocked(SubmissionAttentionReason.SenderDeleted), start);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.SenderDeleted, entry.AttentionReason);
        Assert.Equal([SubmissionAction.ReturnToDraft], entry.Actions);
        Assert.Null(await _fixture.ScalarAsync<long?>("SELECT identity_id FROM submission"));
        Assert.Equal(
            """{"from":"alias@example.com","recipients":["bob@example.org"]}""",
            await _fixture.ScalarAsync<string>("SELECT envelope FROM submission"));
    }

    [Fact]
    public async Task A_deleted_sender_cannot_be_retried_only_returned_to_the_draft()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId alias = await _fixture.AddIdentityAsync(account, "alias@example.com");
        DraftId draft = await _fixture.AddDraftAsync(account, alias);
        SubmissionId submission = await _fixture.CreateAsync(SendingFixture.Request(account, alias, draft));
        await _fixture.WriteAsync(t => t.Connection.Execute("DELETE FROM identity WHERE id = @id", new { id = alias.Value }, t.Transaction));
        await _fixture.Service.BeginAsync(submission, Token);

        Assert.Equal(
            new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.NeedsAttention),
            await _fixture.Service.RetryAsync(submission, Token));
        Assert.Equal(SubmissionCommandStatus.NotAllowed, (await _fixture.Service.DiscardAsync(submission, Token)).Status);
        Assert.Equal(SubmissionCommandStatus.Completed, (await _fixture.Service.ReturnToDraftAsync(submission, Token)).Status);
    }

    [Fact]
    public async Task A_disabled_account_needs_attention_when_the_submission_starts()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0", transaction: t.Transaction));

        Assert.Equal(new SubmissionBlocked(SubmissionAttentionReason.AccountDisabled), await _fixture.Service.BeginAsync(sent.Submission, Token));
        Assert.Equal("account_disabled", await _fixture.ScalarAsync<string>("SELECT attention_reason FROM submission"));
    }

    [Fact]
    public async Task Changed_outgoing_settings_need_attention_when_the_submission_starts()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddHours(1) });
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET outgoing_version = outgoing_version + 1", transaction: t.Transaction));
        await _fixture.FireScheduleAsync(sent.Submission);

        Assert.Equal(new SubmissionBlocked(SubmissionAttentionReason.OutgoingSettingsChanged), await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task A_changed_identity_needs_attention_when_the_submission_starts()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "UPDATE identity SET display_name = 'Renamed', version = version + 1 WHERE id = @id",
            new { id = sent.Identity.Value },
            t.Transaction));

        Assert.Equal(new SubmissionBlocked(SubmissionAttentionReason.OutgoingSettingsChanged), await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task Retrying_after_the_settings_changed_takes_the_current_versions_and_then_starts_with_the_same_identity()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t =>
        {
            t.Connection.Execute("UPDATE account SET outgoing_version = 4", transaction: t.Transaction);
            t.Connection.Execute("UPDATE identity SET version = 2 WHERE id = @id", new { id = sent.Identity.Value }, t.Transaction);
        });
        await _fixture.Service.BeginAsync(sent.Submission, Token);

        SubmissionCommandResult retried = await _fixture.Service.RetryAsync(sent.Submission, Token);
        SubmissionTicket ticket = await _fixture.StartAsync(sent.Submission);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Queued), retried);
        Assert.Equal(sent.Identity, ticket.Identity);
        Assert.Equal((4L, 2L), (await _fixture.QueryAsync<(long, long)>("SELECT outgoing_version, identity_version FROM submission")).Single());
    }

    [Fact]
    public async Task Retrying_after_the_account_was_disabled_and_enabled_again_starts()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0", transaction: t.Transaction));
        await _fixture.Service.BeginAsync(sent.Submission, Token);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 1", transaction: t.Transaction));

        await _fixture.Service.RetryAsync(sent.Submission, Token);

        Assert.IsType<SubmissionStarted>(await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task Retrying_does_not_take_new_versions_for_other_reasons()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(
            sent.Submission,
            new SubmissionPermanentFailure(SubmissionAttentionReason.SenderRejected, new SubmissionError("Server", "SenderRejected", "550 5.7.1"), [], null));
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET outgoing_version = 9", transaction: t.Transaction));

        await _fixture.Service.RetryAsync(sent.Submission, Token);

        Assert.Equal(new SubmissionBlocked(SubmissionAttentionReason.OutgoingSettingsChanged), await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task Paused_sending_keeps_the_submission_queued_without_starting_it()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.Service.SetSendingPausedAsync(sent.Account, paused: true, Token);

        Assert.Equal(new SubmissionNotStartable(SubmissionState.Queued), await _fixture.Service.BeginAsync(sent.Submission, Token));
        Assert.Empty((await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);

        await _fixture.Service.SetSendingPausedAsync(sent.Account, paused: false, Token);
        Assert.Equal([sent.Submission], (await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
        Assert.IsType<SubmissionStarted>(await _fixture.Service.BeginAsync(sent.Submission, Token));
    }

    [Fact]
    public async Task Paused_sending_still_lets_the_schedule_queue_the_submission()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await _fixture.Service.SetSendingPausedAsync(sent.Account, paused: true, Token);

        Assert.True(await _fixture.FireScheduleAsync(sent.Submission));

        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Empty((await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
    }

    [Fact]
    public async Task An_account_submits_one_message_at_a_time_in_creation_order()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        SubmissionId first = await _fixture.CreateAsync(SendingFixture.Request(account, identity, await _fixture.AddDraftAsync(account, identity)));
        SubmissionId second = await _fixture.CreateAsync(SendingFixture.Request(account, identity, await _fixture.AddDraftAsync(account, identity)));

        Assert.Equal([first, second], (await _fixture.Service.ReadStartableAsync(account, Token)).Ready);
        await _fixture.StartAsync(first);

        Assert.Empty((await _fixture.Service.ReadStartableAsync(account, Token)).Ready);
        Assert.Equal(new SubmissionNotStartable(SubmissionState.Queued), await _fixture.Service.BeginAsync(second, Token));

        await _fixture.Service.RecordResultAsync(first, new SubmissionAccepted("250 2.0.0 queued"));
        Assert.Equal([second], (await _fixture.Service.ReadStartableAsync(account, Token)).Ready);
    }

    [Fact]
    public async Task Other_accounts_and_disabled_accounts_are_not_listed()
    {
        SendingFixture.Sent mine = await _fixture.SubmitAsync();
        AccountId other = await _fixture.AddAccountAsync(address: "other@example.com");
        IdentityId otherIdentity = await _fixture.AccountIdentityAsync(other);
        await _fixture.CreateAsync(SendingFixture.Request(other, otherIdentity, await _fixture.AddDraftAsync(other, otherIdentity)));
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = other.Value }, t.Transaction));

        Assert.Equal([mine.Submission], (await _fixture.Service.ReadStartableAsync(mine.Account, Token)).Ready);
        Assert.Empty((await _fixture.Service.ReadStartableAsync(other, Token)).Ready);
    }

    [Fact]
    public async Task A_scheduled_or_missing_submission_cannot_start()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        Assert.Equal(new SubmissionNotStartable(SubmissionState.Scheduled), await _fixture.Service.BeginAsync(sent.Submission, Token));
        Assert.Equal(new SubmissionNotStartable(null), await _fixture.Service.BeginAsync(new SubmissionId(999), Token));
        Assert.Empty((await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
    }
}
