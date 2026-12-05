using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 待寄匣的讀取：每筆的提交與寄件副本狀態、收件者與主旨、排程的時間、最後的錯誤與合法的動作；
/// 完成組只保留 24 小時（寄件副本失敗的除外）；帳號被移除時寄送與它的排程一併刪除並發出通知。
/// </summary>
public sealed class SubmissionReaderTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task An_entry_shows_the_account_recipients_subject_and_times_of_the_submission()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(10) });

        OutboxEntry entry = Assert.Single(await _fixture.Outbox.ListAsync(Token));

        Assert.Equal(sent.Submission, entry.Id);
        Assert.Equal(sent.Account, entry.Account);
        Assert.Equal(sent.Draft, entry.Draft);
        Assert.Equal("Quarterly report", entry.Subject);
        Assert.Equal([new EmailAddress("Bob", "bob@example.org"), new EmailAddress(null, "carol@example.net")], entry.Recipients);
        Assert.Equal(SubmissionState.Scheduled, entry.State);
        Assert.Null(entry.AttentionReason);
        Assert.Equal(new SubmissionSchedule(SendingFixture.Start.AddSeconds(10), IsDelayed: false), entry.Schedule);
        Assert.Equal(0, entry.Attempts);
        Assert.Null(entry.NextAttemptAt);
        Assert.Null(entry.LastError);
        Assert.Empty(entry.RejectedRecipients);
        Assert.Null(entry.ServerResponse);
        Assert.Equal(SendAction.Send, entry.SendAction);
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.NotStarted, null), entry.Copy);
        Assert.Equal(SendingFixture.Start, entry.CreatedAt);
        Assert.Null(entry.AcceptedAt);
        Assert.Equal([SubmissionAction.SendNow, SubmissionAction.ReturnToDraft], entry.Actions);
        Assert.Equal(entry, await _fixture.Outbox.GetAsync(sent.Submission, Token), OutboxEntryComparer.Instance);
    }

    [Fact]
    public async Task Each_state_lists_the_actions_of_the_state_table()
    {
        SubmissionId countdown = (await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) })).Submission;
        SubmissionId delayed = (await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddDays(1) })).Submission;
        SubmissionId queued = (await _fixture.SubmitAsync()).Submission;
        SubmissionId submitting = (await _fixture.SubmitAsync()).Submission;
        await _fixture.StartAsync(submitting);
        SubmissionId unknown = (await _fixture.SubmitAsync()).Submission;
        await _fixture.StartAsync(unknown);
        await _fixture.Service.RecordResultAsync(unknown, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));
        SubmissionId rejected = (await _fixture.SubmitAsync()).Submission;
        await _fixture.StartAsync(rejected);
        await _fixture.Service.RecordResultAsync(
            rejected,
            new SubmissionPermanentFailure(SubmissionAttentionReason.CertificateUntrusted, new SubmissionError("Authentication", "CertificateUntrusted", null), [], null));
        SubmissionId accepted = (await _fixture.SubmitAsync()).Submission;
        await _fixture.StartAsync(accepted);
        await _fixture.Service.RecordResultAsync(accepted, new SubmissionAccepted("250 OK"));

        Dictionary<SubmissionId, OutboxEntry> entries = (await _fixture.Outbox.ListAsync(Token)).ToDictionary(entry => entry.Id);

        Assert.Equal([countdown, delayed, queued, submitting, unknown, rejected, accepted], entries.Keys);
        Assert.Equal([SubmissionAction.SendNow, SubmissionAction.ReturnToDraft], entries[countdown].Actions);
        Assert.Equal([SubmissionAction.SendNow, SubmissionAction.Reschedule, SubmissionAction.ReturnToDraft], entries[delayed].Actions);
        Assert.Equal([SubmissionAction.ReturnToDraft], entries[queued].Actions);
        Assert.Empty(entries[submitting].Actions);
        Assert.Equal([SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft], entries[unknown].Actions);
        Assert.Equal([SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard], entries[rejected].Actions);
        Assert.Empty(entries[accepted].Actions);
        Assert.Equal("250 OK", entries[accepted].ServerResponse);
        Assert.Equal(SendingFixture.Start, entries[accepted].AcceptedAt);
        Assert.Null(entries[accepted].Draft);
        Assert.Null(entries[queued].Schedule);
    }

    [Fact]
    public async Task Accepted_submissions_leave_the_outbox_after_24_hours_unless_the_sent_copy_failed_or_is_unfinished()
    {
        SubmissionId done = await AcceptedAsync(AccountProvider.Gmail);
        SubmissionId copying = await AcceptedAsync(AccountProvider.Imap);
        SubmissionId failed = await AcceptedAsync(AccountProvider.Imap);
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "UPDATE submission SET copy_state = 'failed', copy_error_category = 'Data', copy_error_reason = 'FolderMissing' WHERE id = @id",
            new { id = failed.Value },
            t.Transaction));

        _fixture.Time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        Assert.Equal([done, copying, failed], (await _fixture.Outbox.ListAsync(Token)).Select(entry => entry.Id));

        _fixture.Time.Advance(TimeSpan.FromMinutes(2));
        IReadOnlyList<OutboxEntry> entries = await _fixture.Outbox.ListAsync(Token);
        Assert.Equal([copying, failed], entries.Select(entry => entry.Id));
        Assert.Null(await _fixture.Outbox.GetAsync(done, Token));
        OutboxEntry failedEntry = entries.Single(entry => entry.Id == failed);
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.Failed, new SubmissionError("Data", "FolderMissing", null)), failedEntry.Copy);
        Assert.Equal([SubmissionAction.RetryCopy], failedEntry.Actions);
    }

    [Fact]
    public async Task A_missing_submission_reads_as_null()
    {
        Assert.Null(await _fixture.Outbox.GetAsync(new SubmissionId(42), Token));
        Assert.Empty(await _fixture.Outbox.ListAsync(Token));
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_submissions_and_their_schedules_and_notifies_the_outbox()
    {
        // 兩個帳號的新增與兩次凍結各通知一次
        using var changes = new ChangeCounter(_fixture.Notifier);
        SendingFixture.Sent removed = await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddHours(5) });
        AccountId kept = await _fixture.AddAccountAsync(address: "kept@example.com");
        IdentityId keptIdentity = await _fixture.AccountIdentityAsync(kept);
        SubmissionId keptSubmission = await _fixture.CreateAsync(
            SendingFixture.Request(kept, keptIdentity, await _fixture.AddDraftAsync(kept, keptIdentity)) with { Countdown = TimeSpan.FromSeconds(5) });
        await changes.WaitForCountAsync(4);

        await _fixture.WriteAsync(t => _fixture.Mail.DeleteAccount(t, removed.Account));

        await changes.WaitForCountAsync(5);
        Assert.Equal([keptSubmission], (await _fixture.Outbox.ListAsync(Token)).Select(entry => entry.Id));
        Assert.Empty(await _fixture.SchedulesAsync(removed.Submission));
        Assert.Single(await _fixture.SchedulesAsync(keptSubmission));
    }

    [Fact]
    public async Task Deleting_a_submission_deletes_its_schedules_whatever_their_state()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddHours(5) });
        await _fixture.Service.RescheduleAsync(sent.Submission, SendingFixture.Start.AddHours(6), Token);
        await _fixture.FireScheduleAsync(sent.Submission, missed: true);
        Assert.Equal(["cancelled", "missed"], (await _fixture.SchedulesAsync(sent.Submission)).Select(schedule => schedule.State));

        await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM schedule"));
    }

    private async Task<SubmissionId> AcceptedAsync(AccountProvider provider)
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(provider: provider);
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));
        return sent.Submission;
    }

    /// <summary>比較兩筆待寄匣的列：清單欄位逐項比較，其他欄位以值比較。</summary>
    private sealed class OutboxEntryComparer : IEqualityComparer<OutboxEntry?>
    {
        public static readonly OutboxEntryComparer Instance = new();

        public bool Equals(OutboxEntry? x, OutboxEntry? y) =>
            x is not null && y is not null
            && WithoutLists(x) == WithoutLists(y)
            && x.Recipients.SequenceEqual(y.Recipients)
            && x.RejectedRecipients.SequenceEqual(y.RejectedRecipients)
            && x.Actions.SequenceEqual(y.Actions);

        public int GetHashCode(OutboxEntry? obj) => obj?.Id.GetHashCode() ?? 0;

        private static OutboxEntry WithoutLists(OutboxEntry entry) => entry with
        {
            Recipients = Array.Empty<EmailAddress>(),
            RejectedRecipients = Array.Empty<RejectedRecipient>(),
            Actions = Array.Empty<SubmissionAction>(),
        };
    }
}
