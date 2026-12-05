using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 建立寄送（凍結交易的寄送部分）：排程中或待送出、寄送排程、記下的版本與快照、依供應者的寄件副本政策，
/// 以及寄送、排程與草稿參與者的呼叫一起成功或一起回復。
/// </summary>
public sealed class SubmissionCreationTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Without_a_countdown_the_submission_is_queued_at_once_without_a_schedule()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Empty(await _fixture.SchedulesAsync(sent.Submission));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT is_delayed FROM submission"));
    }

    [Fact]
    public async Task A_countdown_schedules_the_submission_with_one_pending_schedule_due_when_the_countdown_ends()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        Assert.Equal("scheduled", await _fixture.StateAsync(sent.Submission));
        (string state, long dueAt) = Assert.Single(await _fixture.SchedulesAsync(sent.Submission));
        Assert.Equal("pending", state);
        Assert.Equal((SendingFixture.Start + TimeSpan.FromSeconds(5)).ToUnixTimeMilliseconds(), dueAt);
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT is_delayed FROM submission"));
    }

    [Fact]
    public async Task A_delayed_send_is_scheduled_at_the_chosen_time_and_marked_as_delayed()
    {
        DateTimeOffset sendAt = SendingFixture.Start.AddHours(3);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = sendAt });

        Assert.Equal("scheduled", await _fixture.StateAsync(sent.Submission));
        Assert.Equal([("pending", sendAt.ToUnixTimeMilliseconds())], await _fixture.SchedulesAsync(sent.Submission));
        Assert.Equal(1L, await _fixture.ScalarAsync<long>("SELECT is_delayed FROM submission"));
    }

    [Fact]
    public async Task The_submission_keeps_the_frozen_snapshot_envelope_versions_and_display_fields()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        DraftId draft = await _fixture.AddDraftAsync(account, identity);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET outgoing_version = 3", transaction: t.Transaction));
        var sent = new SendingFixture.Sent(
            await _fixture.CreateAsync(SendingFixture.Request(account, identity, draft) with
            {
                Action = SendAction.SendAndArchive,
                ReplyKind = SubmissionReplyKind.Forward,
            }),
            account,
            identity,
            draft);

        SubmissionRow row = (await _fixture.QueryAsync<SubmissionRow>(
            """
            SELECT account_id AS Account, identity_id AS Identity, draft_id AS Draft, content_hash AS Content, size AS Size,
                   envelope AS Envelope, header_message_id AS MessageId, identity_version AS IdentityVersion,
                   outgoing_version AS OutgoingVersion, send_action AS SendAction, reply_kind AS ReplyKind, subject AS Subject,
                   recipients AS Recipients, attempts AS Attempts, copy_state AS CopyState, created_at AS CreatedAt
            FROM submission
            """)).Single();

        Assert.Equal(sent.Account.Value, row.Account);
        Assert.Equal(sent.Identity.Value, row.Identity);
        Assert.Equal(sent.Draft.Value, row.Draft);
        Assert.Equal(SendingFixture.Snapshot.Value, row.Content);
        Assert.Equal(1234L, row.Size);
        Assert.Equal("""{"from":"me@example.com","recipients":["bob@example.org","carol@example.net"]}""", row.Envelope);
        Assert.Equal("abcdefghijklmnopqrstuvwxyz@example.com", row.MessageId);
        Assert.Equal(1L, row.IdentityVersion);
        Assert.Equal(3L, row.OutgoingVersion);
        Assert.Equal("send_and_archive", row.SendAction);
        Assert.Equal("forward", row.ReplyKind);
        Assert.Equal("Quarterly report", row.Subject);
        Assert.Equal("""[{"name":"Bob","address":"bob@example.org"},{"name":null,"address":"carol@example.net"}]""", row.Recipients);
        Assert.Equal(0L, row.Attempts);
        Assert.Equal("not_started", row.CopyState);
        Assert.Equal(SendingFixture.Start.ToUnixTimeMilliseconds(), row.CreatedAt);
    }

    [Theory]
    [InlineData(AccountProvider.Gmail, "server_saves")]
    [InlineData(AccountProvider.Imap, "check_then_append")]
    [InlineData(AccountProvider.Microsoft, "check_then_append")]
    public async Task Gmail_lets_the_server_save_the_sent_copy_and_other_providers_check_then_append(AccountProvider provider, string policy)
    {
        await _fixture.SubmitAsync(provider: provider);

        Assert.Equal(policy, await _fixture.ScalarAsync<string>("SELECT copy_policy FROM submission"));
    }

    [Fact]
    public async Task The_draft_is_marked_submitted_in_the_same_transaction()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        Assert.Equal([("MarkSubmitted", sent.Draft)], _fixture.Drafts.Calls);
        Assert.Equal("submitted", await _fixture.ScalarAsync<string>("SELECT state FROM draft WHERE id = @id", new { id = sent.Draft.Value }));
    }

    [Fact]
    public async Task When_the_draft_refuses_to_be_submitted_the_submission_and_its_schedule_are_rolled_back()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        DraftId draft = await _fixture.AddDraftAsync(account, identity);
        _fixture.Drafts.FailOnMarkSubmitted = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _fixture.CreateAsync(SendingFixture.Request(account, identity, draft) with { Countdown = TimeSpan.FromSeconds(10) }));

        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM submission"));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM schedule"));
        Assert.Equal("editing", await _fixture.ScalarAsync<string>("SELECT state FROM draft WHERE id = @id", new { id = draft.Value }));
    }

    [Fact]
    public async Task When_the_freezing_transaction_fails_after_the_submission_was_created_everything_is_rolled_back()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        DraftId draft = await _fixture.AddDraftAsync(account, identity);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.WriteAsync(t =>
        {
            _fixture.Store.Create(t, SendingFixture.Request(account, identity, draft) with { Countdown = TimeSpan.FromSeconds(10) });
            throw new InvalidOperationException("The rest of the freeze failed.");
        }));

        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM submission"));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM schedule"));
        Assert.Equal("editing", await _fixture.ScalarAsync<string>("SELECT state FROM draft WHERE id = @id", new { id = draft.Value }));
    }

    [Fact]
    public async Task A_draft_is_frozen_into_at_most_one_submission()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.CreateAsync(SendingFixture.Request(sent.Account, sent.Identity, sent.Draft)));

        Assert.Equal(1L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM submission WHERE draft_id = @id", new { id = sent.Draft.Value }));
    }

    [Fact]
    public async Task An_identity_of_another_account_is_refused()
    {
        AccountId first = await _fixture.AddAccountAsync(address: "first@example.com");
        AccountId second = await _fixture.AddAccountAsync(address: "second@example.com");
        IdentityId foreign = await _fixture.AccountIdentityAsync(second);
        DraftId draft = await _fixture.AddDraftAsync(first);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.CreateAsync(SendingFixture.Request(first, foreign, draft)));

        Assert.Empty(_fixture.Drafts.Calls);
    }

    [Fact]
    public async Task A_delayed_send_must_be_in_the_future_and_has_no_countdown()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        DraftId draft = await _fixture.AddDraftAsync(account, identity);
        NewSubmission request = SendingFixture.Request(account, identity, draft);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _fixture.CreateAsync(request with { SendAt = SendingFixture.Start }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _fixture.CreateAsync(request with { SendAt = SendingFixture.Start.AddHours(1), Countdown = TimeSpan.FromSeconds(5) }));
        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.CreateAsync(request with { Envelope = new SubmissionEnvelope("me@example.com", []) }));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM submission"));
    }

    [Fact]
    public async Task The_outbox_is_notified_only_after_the_freezing_transaction_committed()
    {
        AccountId account = await _fixture.AddAccountAsync();
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        DraftId draft = await _fixture.AddDraftAsync(account, identity);
        using var changes = new ChangeCounter(_fixture.Notifier);
        var gate = new Gate();
        var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task notified = changes.NextAsync();

        Task freezing = _fixture.WriteAsync(t =>
        {
            _fixture.Store.Create(t, SendingFixture.Request(account, identity, draft));
            created.SetResult();
            gate.Wait();
        });
        await created.Task.WaitAsync(StorageScratch.Timeout, Token);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Token);

        Assert.Equal(0, changes.Count);
        gate.Open();
        await freezing;
        await notified.WaitAsync(StorageScratch.Timeout, Token);
        Assert.Single(await _fixture.Outbox.ListAsync(Token));
    }

    private sealed record SubmissionRow(
        long Account,
        long Identity,
        long Draft,
        string Content,
        long Size,
        string Envelope,
        string MessageId,
        long IdentityVersion,
        long OutgoingVersion,
        string SendAction,
        string ReplyKind,
        string Subject,
        string Recipients,
        long Attempts,
        string CopyState,
        long CreatedAt);
}
