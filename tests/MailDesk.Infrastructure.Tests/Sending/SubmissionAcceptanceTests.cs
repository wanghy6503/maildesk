using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 提交被接受之後：寄件副本依政策開始、送出後的處理在完成前被記下、草稿被刪除；核對找到時以找到的副本完成；
/// 完成的寄送在保留期限之後刪除，寄件副本失敗或還在進行的保留。
/// </summary>
public sealed class SubmissionAcceptanceTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Accepting_records_the_server_response_and_time_clears_the_draft_and_starts_the_sent_copy_after_a_delay()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);

        SubmissionCommandResult result = await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted("250 2.0.0 Ok: queued as MD000001"));

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Accepted), result);
        AcceptedRow row = (await _fixture.QueryAsync<AcceptedRow>(
            "SELECT accepted_at AS AcceptedAt, server_response AS Response, draft_id AS Draft, copy_state AS CopyState, copy_next_attempt_at AS CopyNext FROM submission")).Single();
        Assert.Equal(SendingFixture.Start.ToUnixTimeMilliseconds(), row.AcceptedAt);
        Assert.Equal("250 2.0.0 Ok: queued as MD000001", row.Response);
        Assert.Null(row.Draft);
        Assert.Equal("pending", row.CopyState);
        Assert.Equal((SendingFixture.Start + TimeSpan.FromSeconds(30)).ToUnixTimeMilliseconds(), row.CopyNext);
        Assert.Equal(("CompleteSent", sent.Draft), _fixture.Drafts.Calls[^1]);
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM draft"));
    }

    [Fact]
    public async Task When_the_server_saves_the_sent_copy_nothing_is_appended()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(provider: AccountProvider.Gmail);
        await _fixture.StartAsync(sent.Submission);

        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.ServerSaves, SentCopyState.NotNeeded, null), entry.Copy);
        Assert.Null(await _fixture.ScalarAsync<long?>("SELECT copy_next_attempt_at FROM submission"));
    }

    [Fact]
    public async Task Accepting_a_reply_records_post_send_work_until_it_is_completed()
    {
        AccountId account = await _fixture.AddAccountAsync();
        MessageId source = await SourceMessageAsync(account);
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        SubmissionId submission = await _fixture.CreateAsync(SendingFixture.Request(account, identity, await _fixture.AddDraftAsync(account, identity)) with
        {
            SourceMessage = source,
            ReplyKind = SubmissionReplyKind.Reply,
            Action = SendAction.SendAndArchive,
        });
        await _fixture.StartAsync(submission);
        await _fixture.Service.RecordResultAsync(submission, new SubmissionAccepted(null));

        IReadOnlyList<PostSendWork> work = await _fixture.WriteAsync(t => _fixture.Store.ReadPostSendWork(t, account));

        Assert.Equal([new PostSendWork(submission, account, source, SubmissionReplyKind.Reply, SendAction.SendAndArchive)], work);
        Assert.True(await _fixture.WriteAsync(t => _fixture.Store.CompletePostSend(t, submission)));
        Assert.False(await _fixture.WriteAsync(t => _fixture.Store.CompletePostSend(t, submission)));
        Assert.Empty(await _fixture.WriteAsync(t => _fixture.Store.ReadPostSendWork(t, account)));
    }

    [Fact]
    public async Task A_new_message_has_no_post_send_work()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        await _fixture.StartAsync(sent.Submission);

        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));

        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT post_send_pending FROM submission"));
        Assert.Empty(await _fixture.WriteAsync(t => _fixture.Store.ReadPostSendWork(t, sent.Account)));
    }

    [Fact]
    public async Task A_sent_copy_found_by_reconciliation_accepts_the_unknown_outcome_and_is_the_sent_copy()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        FolderId sentFolder = await _fixture.WriteAsync(t => _fixture.Mail.UpsertCollection(t, sent.Account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent));
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));

        SubmissionCommandResult result = await _fixture.Service.CompleteWithFoundCopyAsync(sent.Submission, new FoundSentCopy(sentFolder, 7, 42), Token);

        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Accepted), result);
        (string copyState, long folder, long epoch, long uid) = (await _fixture.QueryAsync<(string, long, long, long)>(
            "SELECT copy_state, copy_folder_id, copy_uid_validity, copy_uid FROM submission")).Single();
        Assert.Equal(("done", sentFolder.Value, 7L, 42L), (copyState, folder, epoch, uid));
        Assert.Equal(("CompleteSent", sent.Draft), _fixture.Drafts.Calls[^1]);
    }

    [Fact]
    public async Task Reconciliation_completes_only_unknown_outcomes_with_a_folder_of_the_same_account()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        AccountId other = await _fixture.AddAccountAsync(address: "other@example.com");
        FolderId foreign = await _fixture.WriteAsync(t => _fixture.Mail.UpsertCollection(t, other, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent));
        FolderId own = await _fixture.WriteAsync(t => _fixture.Mail.UpsertCollection(t, sent.Account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent));

        Assert.Equal(
            new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued),
            await _fixture.Service.CompleteWithFoundCopyAsync(sent.Submission, new FoundSentCopy(own, 1, 1), Token));

        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "TimedOut", null)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _fixture.Service.CompleteWithFoundCopyAsync(sent.Submission, new FoundSentCopy(foreign, 1, 1), Token));
        Assert.Equal("unknown", await _fixture.StateAsync(sent.Submission));
    }

    [Fact]
    public async Task Finished_submissions_are_purged_after_the_retention_but_failed_or_unfinished_copies_are_kept()
    {
        SubmissionId done = await AcceptedAsync(AccountProvider.Gmail);
        SubmissionId copying = await AcceptedAsync(AccountProvider.Imap);
        SubmissionId failed = await AcceptedAsync(AccountProvider.Imap);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE submission SET copy_state = 'failed' WHERE id = @id", new { id = failed.Value }, t.Transaction));
        SubmissionId waiting = (await _fixture.SubmitAsync()).Submission;

        Assert.Equal(0, await _fixture.WriteAsync(t => _fixture.Store.PurgeFinished(t, SendingFixture.Start)));
        Assert.Equal(1, await _fixture.WriteAsync(t => _fixture.Store.PurgeFinished(t, SendingFixture.Start.AddHours(1))));

        Assert.Null(await _fixture.StateAsync(done));
        Assert.Equal("accepted", await _fixture.StateAsync(copying));
        Assert.Equal("accepted", await _fixture.StateAsync(failed));
        Assert.Equal("queued", await _fixture.StateAsync(waiting));
    }

    [Fact]
    public async Task Unfinished_post_send_work_keeps_a_finished_submission()
    {
        AccountId account = await _fixture.AddAccountAsync(AccountProvider.Gmail);
        IdentityId identity = await _fixture.AccountIdentityAsync(account);
        SubmissionId submission = await _fixture.CreateAsync(SendingFixture.Request(account, identity, await _fixture.AddDraftAsync(account, identity)) with
        {
            SourceMessage = await SourceMessageAsync(account),
            ReplyKind = SubmissionReplyKind.Forward,
        });
        await _fixture.StartAsync(submission);
        await _fixture.Service.RecordResultAsync(submission, new SubmissionAccepted(null));

        Assert.Equal(0, await _fixture.WriteAsync(t => _fixture.Store.PurgeFinished(t, SendingFixture.Start.AddHours(1))));
        await _fixture.WriteAsync(t => _fixture.Store.CompletePostSend(t, submission));
        Assert.Equal(1, await _fixture.WriteAsync(t => _fixture.Store.PurgeFinished(t, SendingFixture.Start.AddHours(1))));
    }

    private async Task<SubmissionId> AcceptedAsync(AccountProvider provider)
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(provider: provider);
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));
        return sent.Submission;
    }

    private Task<MessageId> SourceMessageAsync(AccountId account) =>
        _fixture.WriteAsync(t =>
        {
            FolderId inbox = _fixture.Mail.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            StoredMessage stored = _fixture.Mail.WriteMessage(t, account, TestMail.Message("<source@example.org>", from: "bob@example.org"));
            _fixture.Mail.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.None);
            return stored.Id;
        });

    private sealed record AcceptedRow(long AcceptedAt, string Response, long? Draft, string CopyState, long? CopyNext);
}
