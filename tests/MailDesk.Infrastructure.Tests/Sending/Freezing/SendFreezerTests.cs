using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Compose;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Sending.Freezing;

/// <summary>
/// 送出前檢查的事實、寄送前等待附件，以及凍結：以草稿修訂為條件建立寄送、草稿改為已提交、換身分網域時換新 Message-ID、
/// 倒數與延後寄送的排程，以及每一種不凍結的情形都不寫入任何東西。
/// </summary>
public sealed class SendFreezerTests : IAsyncDisposable
{
    private readonly FreezeFixture _fixture = new();

    private static CancellationToken Token => ComposeFixture.Token;

    private DraftService Drafts => _fixture.Compose.Service;

    private SendFreezer Freezer => _fixture.Freezer;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_complete_draft_passes_the_check_at_its_latest_revision()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");

        SendPreparation? preparation = await Freezer.PrepareAsync(draft, "See you tomorrow", 0, Token);

        Assert.NotNull(preparation);
        Assert.Equal((draft, 2L, false), (preparation.Draft, preparation.Revision, preparation.HasPendingAttachments));
        Assert.True(preparation.Check.CanSend);
        Assert.Empty(preparation.Check.Warnings);
        Assert.Equal("bob@example.org", Assert.Single(preparation.Addresses.To).Address);
    }

    [Fact]
    public async Task The_check_reports_a_missing_or_unavailable_sender_and_the_warnings_from_the_editor_facts()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId noSender = await _fixture.DraftAsync(identity: null, subject: string.Empty);
        DraftId disabled = await _fixture.DraftAsync(account.Identity, "Agenda");
        await _fixture.Compose.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0", transaction: t.Transaction));

        SendPreparation first = (await Freezer.PrepareAsync(noSender, "The report is attached", 2, Token))!;
        SendPreparation second = (await Freezer.PrepareAsync(disabled, string.Empty, 0, Token))!;

        Assert.Equal(SendBlockerKind.NoIdentity, first.Check.Blockers[0].Kind);
        Assert.Equal(
            [new SendWarning(SendWarningKind.EmptySubject), new SendWarning(SendWarningKind.MissingAttachment), new SendWarning(SendWarningKind.UnfilledVariables, 2)],
            first.Check.Warnings);
        Assert.Equal(SendBlockerKind.IdentityUnavailable, Assert.Single(second.Check.Blockers).Kind);
    }

    [Fact]
    public async Task A_draft_that_is_not_being_edited_has_nothing_to_check()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        Assert.True(await Drafts.DiscardAsync(draft, Token));

        Assert.Null(await Freezer.PrepareAsync(draft, string.Empty, 0, Token));
        Assert.Null(await Freezer.PrepareAsync(new DraftId(999), string.Empty, 0, Token));
    }

    [Fact]
    public async Task Freezing_with_a_countdown_creates_a_scheduled_submission_from_the_saved_revision_and_submits_the_draft()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        string messageId = (await Drafts.GetAsync(draft, Token))!.MessageIdHeader;
        DraftChangeKinds published = DraftChangeKinds.None;
        using IDisposable watch = _fixture.Compose.Feed.Watch(draft, kinds => published |= kinds);

        SendFreezeResult result = await Freezer.FreezeAsync(new SendFreezeRequest(draft, 2) { Countdown = TimeSpan.FromSeconds(5) }, Token);

        Assert.Equal(SendFreezeStatus.Frozen, result.Status);
        Assert.Equal(DraftState.Submitted, (await Drafts.GetAsync(draft, Token))!.State);
        Assert.True(published.HasFlag(DraftChangeKinds.State));
        FreezeFixture.SubmissionRow row = _fixture.Submission(result.Submission!.Value);
        Assert.Equal(("scheduled", 0L, "send", messageId.Trim('<', '>')), (row.State, row.IsDelayed, row.SendAction, row.HeaderMessageId));
        Assert.Equal(1L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM schedule WHERE kind = 'send' AND state = 'pending'"));

        MimeMessage snapshot = _fixture.Snapshot(row.ContentHash);
        Assert.Equal("Agenda", snapshot.Subject);
        Assert.Equal(messageId.Trim('<', '>'), snapshot.MessageId);
        Assert.Equal("bob@example.org", Assert.Single(snapshot.To.Mailboxes).Address);
    }

    [Fact]
    public async Task Freezing_without_a_countdown_queues_the_submission_at_once()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");

        SendFreezeResult result = await Freezer.FreezeAsync(new SendFreezeRequest(draft, 2), Token);

        Assert.Equal("queued", _fixture.Submission(result.Submission!.Value).State);
        Assert.Equal(0L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM schedule"));
    }

    [Fact]
    public async Task A_draft_saved_again_after_the_check_is_not_frozen_and_nothing_is_written()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        SendPreparation preparation = (await Freezer.PrepareAsync(draft, string.Empty, 0, Token))!;
        Assert.Equal(DraftSaveStatus.Saved, (await Drafts.SaveAsync(FreezeFixture.Save(draft, preparation.Revision, account.Identity, "Changed elsewhere"), Token)).Status);

        SendFreezeResult result = await Freezer.FreezeAsync(new SendFreezeRequest(draft, preparation.Revision) { Countdown = TimeSpan.FromSeconds(5) }, Token);

        Assert.Equal(SendFreezeStatus.DraftChanged, result.Status);
        Assert.Null(result.Submission);
        Assert.Equal(DraftState.Editing, (await Drafts.GetAsync(draft, Token))!.State);
        Assert.Equal(0L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM submission"));
        Assert.Equal(0L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM schedule"));
    }

    [Fact]
    public async Task A_sender_from_another_domain_gives_the_snapshot_a_new_message_id_that_is_written_back_to_the_draft()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        IdentityId alias = await _fixture.AliasAsync(account, "sales@example.net");
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        string original = (await Drafts.GetAsync(draft, Token))!.MessageIdHeader;
        Assert.Equal(DraftSaveStatus.Saved, (await Drafts.SaveAsync(FreezeFixture.Save(draft, 2, alias, "Agenda"), Token)).Status);

        SendFreezeResult result = await Freezer.FreezeAsync(new SendFreezeRequest(draft, 3), Token);

        Assert.Equal(SendFreezeStatus.Frozen, result.Status);
        string replaced = (await Drafts.GetAsync(draft, Token))!.MessageIdHeader;
        Assert.NotEqual(original, replaced);
        Assert.Equal("example.net", DraftMessageId.DomainOf(replaced));
        FreezeFixture.SubmissionRow row = _fixture.Submission(result.Submission!.Value);
        Assert.Equal(replaced.Trim('<', '>'), row.HeaderMessageId);
        Assert.Equal(replaced.Trim('<', '>'), _fixture.Snapshot(row.ContentHash).MessageId);
        Assert.Equal("sales@example.net", _fixture.Snapshot(row.ContentHash).From.Mailboxes.Single().Address);
    }

    [Fact]
    public async Task A_delayed_send_is_scheduled_at_the_chosen_time_and_a_time_already_past_is_refused()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId later = await _fixture.DraftAsync(account.Identity, "Later");
        DraftId past = await _fixture.DraftAsync(account.Identity, "Past");
        DateTimeOffset sendAt = ComposeFixture.Start.AddHours(3);

        SendFreezeResult delayed = await Freezer.FreezeAsync(new SendFreezeRequest(later, 2) { SendAt = sendAt }, Token);
        SendFreezeResult refused = await Freezer.FreezeAsync(new SendFreezeRequest(past, 2) { SendAt = ComposeFixture.Start }, Token);

        FreezeFixture.SubmissionRow row = _fixture.Submission(delayed.Submission!.Value);
        Assert.Equal(("scheduled", 1L), (row.State, row.IsDelayed));
        Assert.Equal(sendAt.ToUnixTimeMilliseconds(), _fixture.Compose.Scalar<long>("SELECT due_at FROM schedule WHERE owner_id = @id", new { id = delayed.Submission!.Value.Value }));
        Assert.Equal(SendFreezeStatus.SendTimeInPast, refused.Status);
        Assert.Equal(DraftState.Editing, (await Drafts.GetAsync(past, Token))!.State);
    }

    [Fact]
    public async Task A_countdown_and_a_send_time_together_are_rejected()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");

        await Assert.ThrowsAsync<ArgumentException>(() => Freezer.FreezeAsync(
            new SendFreezeRequest(draft, 2) { Countdown = TimeSpan.FromSeconds(5), SendAt = ComposeFixture.Start.AddHours(1) },
            Token));
    }

    [Fact]
    public async Task A_draft_without_a_usable_sender_or_recipients_is_not_frozen()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId noSender = await _fixture.DraftAsync(identity: null, subject: "Agenda");
        DraftId noRecipients = await _fixture.DraftAsync(account.Identity, "Agenda", DraftAddresses.Empty);

        Assert.Equal(SendFreezeStatus.IdentityUnavailable, (await Freezer.FreezeAsync(new SendFreezeRequest(noSender, 2), Token)).Status);
        Assert.Equal(SendFreezeStatus.NoRecipients, (await Freezer.FreezeAsync(new SendFreezeRequest(noRecipients, 2), Token)).Status);
        Assert.Equal(0L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM submission"));
    }

    [Fact]
    public async Task A_draft_that_is_no_longer_edited_is_not_frozen()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        Assert.Equal(SendFreezeStatus.Frozen, (await Freezer.FreezeAsync(new SendFreezeRequest(draft, 2), Token)).Status);

        Assert.Equal(SendFreezeStatus.DraftNotEditable, (await Freezer.FreezeAsync(new SendFreezeRequest(draft, 2), Token)).Status);
        Assert.Equal(1L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM submission"));
    }

    [Fact]
    public async Task Send_and_archive_keeps_the_reply_source_and_a_new_message_is_frozen_as_a_plain_send()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        StoredMessage source = await _fixture.Compose.ReceivedAsync(account, "<p>Hello</p>");
        DraftId reply = (await Drafts.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token)).Draft!.Value;
        await Drafts.WaitForAttachmentsAsync(reply, Token);
        long revision = (await Drafts.GetAsync(reply, Token))!.Revision;
        DraftId fresh = await _fixture.DraftAsync(account.Identity, "Agenda");

        SendFreezeResult archived = await Freezer.FreezeAsync(new SendFreezeRequest(reply, revision) { Action = SendAction.SendAndArchive }, Token);
        SendFreezeResult plain = await Freezer.FreezeAsync(new SendFreezeRequest(fresh, 2) { Action = SendAction.SendAndArchive }, Token);

        FreezeFixture.SubmissionRow replyRow = _fixture.Submission(archived.Submission!.Value);
        Assert.Equal(("send_and_archive", "reply", (long?)source.Id.Value), (replyRow.SendAction, replyRow.ReplyKind, replyRow.SourceMessageId));
        FreezeFixture.SubmissionRow plainRow = _fixture.Submission(plain.Submission!.Value);
        Assert.Equal(("send", (string?)null, (long?)null), (plainRow.SendAction, plainRow.ReplyKind, plainRow.SourceMessageId));
    }

    [Fact]
    public async Task Waiting_for_attachments_ends_when_they_are_done_and_gives_up_after_twenty_seconds()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        var stuck = new StuckAttachmentDrafts(Drafts);
        SendFreezer waiting = _fixture.CreateFreezer(stuck);

        Assert.True(await Freezer.WaitForAttachmentsAsync(draft, Token));

        Task<bool> wait = waiting.WaitForAttachmentsAsync(draft, Token);
        _fixture.Compose.Time.Advance(TimeSpan.FromSeconds(19));
        Assert.False(wait.IsCompleted);
        _fixture.Compose.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await wait);
    }

    [Fact]
    public async Task The_check_reports_attachments_still_being_added()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Agenda");
        await _fixture.Compose.WriteAsync(t => t.Connection.Execute(
            """
            INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, source, state)
            VALUES (@draft, 1, 'report.pdf', 'application/pdf', 10, 'file', 'adding')
            """,
            new { draft = draft.Value },
            t.Transaction));

        SendPreparation preparation = (await Freezer.PrepareAsync(draft, string.Empty, 0, Token))!;

        Assert.True(preparation.HasPendingAttachments);
        Assert.Equal(SendFreezeStatus.AttachmentsNotReady, (await Freezer.FreezeAsync(new SendFreezeRequest(draft, preparation.Revision), Token)).Status);
    }
}
