using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts;

/// <summary>
/// 草稿的寫入模型：條件式的整份保存、未修改的判定、改屬其他帳號、開啟與關閉、捨棄的 10 秒復原與之後的刪除、
/// 伺服器草稿的墓碑、當機後的清單、寄送參與者的三個方法、回覆互轉、附件的順序與上限，以及帳號與來源被刪除時。
/// </summary>
public sealed class DraftStoreTests : IDisposable
{
    private readonly MailFixture _mail = new();

    private DraftStore Drafts => _mail.Drafts;

    public void Dispose() => _mail.Dispose();

    [Fact]
    public async Task A_save_writes_the_whole_draft_only_at_the_expected_revision()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account) with { ImportHtml = "<p>imported</p>" });
        Assert.Equal(1L, _mail.Facts(draft).Revision);

        DraftSaveOutcome stale = await SaveAsync(draft, revision: 0, Content(account, "Stale"));
        DraftSaveOutcome saved = await SaveAsync(draft, revision: 1, Content(account, "Second"));
        DraftSaveOutcome conflict = await SaveAsync(draft, revision: 1, Content(account, "Third"));

        Assert.Equal((DraftSaveStatus.Conflict, 1L), (stale.Status, stale.Revision));
        Assert.Equal((DraftSaveStatus.Saved, 2L), (saved.Status, saved.Revision));
        Assert.Equal((DraftSaveStatus.Conflict, 2L), (conflict.Status, conflict.Revision));
        Assert.Equal("Second", _mail.Scalar<string>("SELECT subject FROM draft WHERE id = @id", new { id = draft.Value }));
        Assert.Null(_mail.Facts(draft).ImportHtml);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_save_updates_the_local_draft_message_and_its_saved_time()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        _mail.Time.Advance(TimeSpan.FromMinutes(5));

        DraftSaveOutcome saved = await SaveAsync(draft, 1, Content(account, "Quarterly report") with
        {
            Addresses = new DraftAddresses([new EmailAddress(null, "bob@example.org")], [new EmailAddress("Carol", "carol@example.net")], []),
            Text = "  First   line\nsecond line " + new string('x', 500),
        });

        long message = _mail.Facts(draft).Message!.Value;
        (string subject, string addresses, long receivedAt, string snippet) = _mail.Connection.QuerySingle<(string, string, long, string)>(
            "SELECT subject, addresses, received_at, snippet FROM message WHERE id = @id", new { id = message });
        Assert.Equal("Quarterly report", subject);
        Assert.Contains("bob@example.org", addresses, StringComparison.Ordinal);
        Assert.Contains("carol@example.net", addresses, StringComparison.Ordinal);
        Assert.Contains(account.Address, addresses, StringComparison.Ordinal);
        Assert.Equal(saved.SavedAt!.Value.ToUnixTimeMilliseconds(), receivedAt);
        Assert.Equal(MailFixture.Start.AddMinutes(5), saved.SavedAt);
        Assert.StartsWith("First line second line xxx", snippet, StringComparison.Ordinal);
        Assert.Equal(400, snippet.Length);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_draft_stays_pristine_until_a_save_carries_a_user_modification()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        await SaveAsync(draft, 1, Content(account, "Hello"), userModified: false);
        Assert.Equal(1L, _mail.Facts(draft).Pristine);

        await SaveAsync(draft, 2, Content(account, "Hello!"), userModified: true);
        await SaveAsync(draft, 3, Content(account, "Hello!"), userModified: false);
        Assert.Equal(0L, _mail.Facts(draft).Pristine);
    }

    [Fact]
    public async Task A_new_draft_moves_to_the_account_of_its_new_identity_leaving_a_tombstone_for_its_server_copy()
    {
        TestAccount first = await _mail.ImapAsync("first@example.com");
        TestAccount second = await _mail.ImapAsync("second@example.com");
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(first, "<moving@example.com>"));
        long oldThread = _mail.Facts(draft).Thread!.Value;
        StoredMessage server = await _mail.ServerCopyAsync(first, "<moving@example.com>", uid: 40);
        await _mail.RecordServerCopyAsync(draft, first.Drafts!.Value, 40);

        DraftSaveOutcome saved = await SaveAsync(draft, 1, Content(second, "Moved"));

        Assert.Equal(DraftSaveStatus.Saved, saved.Status);
        DraftFacts facts = _mail.Facts(draft);
        Assert.Equal(second.Id.Value, facts.Account);
        Assert.Equal(("local", (long?)null), (facts.RemoteState, facts.RemoteUid));
        Assert.Equal(second.Id.Value, _mail.Scalar<long>("SELECT account_id FROM thread WHERE id = @id", new { id = facts.Thread }));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM thread WHERE id = @id", new { id = oldThread }));

        // 原帳號的伺服器副本由一份立即可以刪除的墓碑記錄，所以在原帳號中仍不顯示
        (long tombstone, long discardedAt, long remoteUid) = _mail.Connection.QuerySingle<(long, long, long)>(
            "SELECT id, discarded_at, remote_uid FROM draft WHERE account_id = @account AND state = 'discarded'", new { account = first.Id.Value });
        Assert.NotEqual(draft.Value, tombstone);
        Assert.Equal(40L, remoteUid);
        Assert.Equal(MailFixture.Start.ToUnixTimeMilliseconds() - (long)DraftStore.UndoWindow.TotalMilliseconds, discardedAt);
        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.False(await _mail.WriteAsync(t => Drafts.UndoDiscard(t, new DraftId(tombstone))));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_reply_cannot_take_an_identity_of_another_account()
    {
        TestAccount first = await _mail.ImapAsync("first@example.com");
        TestAccount second = await _mail.ImapAsync("second@example.com");
        StoredMessage source = await _mail.DeliverAsync(first.Id, first.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        DraftId draft = await _mail.CreateDraftAsync(_mail.Reply(first, source, "<source@example.net>"));

        DraftSaveOutcome rejected = await SaveAsync(draft, 1, Content(second, "Re: Subject"));

        Assert.Equal(DraftSaveStatus.InvalidIdentity, rejected.Status);
        Assert.Equal(first.Id.Value, _mail.Facts(draft).Account);
    }

    [Fact]
    public async Task Closing_deletes_a_pristine_draft_and_keeps_a_modified_one()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId pristine = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        DraftId modified = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        await SaveAsync(modified, 1, Content(account, "Edited"));
        await _mail.WriteAsync(t => DraftStore.Open(t, pristine) && DraftStore.Open(t, modified));
        long pristineThread = _mail.Facts(pristine).Thread!.Value;

        DraftCloseResult first = await _mail.WriteAsync(t => Drafts.Close(t, pristine));
        DraftCloseResult second = await _mail.WriteAsync(t => Drafts.Close(t, modified));

        Assert.Equal((DraftCloseResult.Deleted, DraftCloseResult.Closed), (first, second));
        Assert.False(_mail.DraftExists(pristine));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM thread WHERE id = @id", new { id = pristineThread }));
        Assert.Equal(0L, _mail.Facts(modified).IsOpen);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_discarded_draft_can_be_restored_within_ten_seconds_with_its_local_draft_message()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        await SaveAsync(draft, 1, Content(account, "Keep me"));
        long savedAt = _mail.Scalar<long>("SELECT updated_at FROM draft WHERE id = @id", new { id = draft.Value });

        Assert.True(await _mail.WriteAsync(t => Drafts.Discard(t, draft), ChangeOrigin.LocalAction));
        Assert.Equal(("discarded", (long?)null), (_mail.Facts(draft).State, _mail.Facts(draft).Message));
        Assert.Equal((0L, 0L), _mail.Counts(account.Drafts!.Value));

        _mail.Time.Advance(DraftStore.UndoWindow - TimeSpan.FromMilliseconds(1));
        Assert.True(await _mail.WriteAsync(t => Drafts.UndoDiscard(t, draft), ChangeOrigin.LocalAction));

        DraftFacts facts = _mail.Facts(draft);
        Assert.Equal("editing", facts.State);
        Assert.Equal(savedAt, _mail.Scalar<long>("SELECT received_at FROM message WHERE id = @id", new { id = facts.Message }));
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task After_ten_seconds_a_discarded_draft_cannot_be_restored_and_is_deleted_unless_it_has_a_server_copy()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId local = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        DraftId synced = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        await _mail.RecordServerCopyAsync(synced, account.Drafts!.Value, 77);
        await _mail.WriteAsync(t => Drafts.Discard(t, local) && Drafts.Discard(t, synced));

        _mail.Time.Advance(DraftStore.UndoWindow);
        bool restored = await _mail.WriteAsync(t => Drafts.UndoDiscard(t, local));
        IReadOnlyList<DraftId> purged = await _mail.WriteAsync(t => Drafts.PurgeExpiredDiscards(t));

        Assert.False(restored);
        Assert.Equal([local], purged);
        Assert.False(_mail.DraftExists(local));
        Assert.Equal("discarded", _mail.Facts(synced).State);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Discarding_a_server_draft_leaves_a_tombstone_that_hides_it_until_undone()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage server = await _mail.ServerCopyAsync(account, "<other-client@example.com>", uid: 12);

        DraftId? tombstone = await _mail.WriteAsync(t => Drafts.DiscardServerDraft(t, server.Id), ChangeOrigin.LocalAction);

        DraftFacts facts = _mail.Facts(tombstone!.Value);
        Assert.Equal(("discarded", "other-client@example.com", 12L), (facts.State, facts.Header, facts.RemoteUid!.Value));
        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.Null(await _mail.WriteAsync(t => Drafts.DiscardServerDraft(t, server.Id)));
        _mail.AssertConsistent();

        Assert.True(await _mail.WriteAsync(t => Drafts.UndoDiscard(t, tombstone.Value), ChangeOrigin.LocalAction));

        Assert.False(_mail.DraftExists(tombstone.Value));
        Assert.False(_mail.MessageState(server.Id).Superseded);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Discarding_a_message_that_is_not_a_server_draft_does_nothing()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage sent = await _mail.ServerCopyAsync(account, "<sent@example.com>", asDraft: false);
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        Assert.Null(await _mail.WriteAsync(t => Drafts.DiscardServerDraft(t, sent.Id)));
        Assert.Null(await _mail.WriteAsync(t => Drafts.DiscardServerDraft(t, new MessageId(_mail.Facts(draft).Message!.Value))));
    }

    [Fact]
    public async Task Drafts_left_open_by_a_crash_are_listed_once_and_pristine_ones_are_deleted()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId pristine = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        DraftId edited = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        DraftId closed = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        await SaveAsync(edited, 1, Content(account, "Unsaved work"));
        await SaveAsync(closed, 1, Content(account, "Closed normally"));
        await _mail.WriteAsync(t => DraftStore.Open(t, pristine) && DraftStore.Open(t, edited));

        IReadOnlyList<OpenDraftRecovery> recovered = await _mail.WriteAsync(t => Drafts.RecoverOpenDrafts(t));
        IReadOnlyList<OpenDraftRecovery> again = await _mail.WriteAsync(t => Drafts.RecoverOpenDrafts(t));

        OpenDraftRecovery only = Assert.Single(recovered);
        Assert.Equal((edited, "Unsaved work", DraftKind.New), (only.Draft, only.Subject, only.Kind));
        Assert.Empty(again);
        Assert.False(_mail.DraftExists(pristine));
        Assert.Equal(0L, _mail.Facts(edited).IsOpen);
        Assert.True(_mail.DraftExists(closed));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Submitting_removes_the_local_draft_message_with_its_thread_and_returning_recreates_them()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        long thread = _mail.Facts(draft).Thread!.Value;

        await _mail.WriteAsync(t => Drafts.MarkSubmitted(t, draft), ChangeOrigin.LocalAction);

        DraftFacts submitted = _mail.Facts(draft);
        Assert.Equal(("submitted", (long?)null, 0L), (submitted.State, submitted.Message, submitted.Pristine));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM thread WHERE id = @id", new { id = thread }));
        Assert.Equal((0L, 0L), _mail.Counts(account.Drafts!.Value));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _mail.WriteAsync(t => Drafts.MarkSubmitted(t, draft)));
        _mail.AssertConsistent();

        await _mail.WriteAsync(t => Drafts.ReturnToEditing(t, draft), ChangeOrigin.LocalAction);

        DraftFacts returned = _mail.Facts(draft);
        Assert.Equal("editing", returned.State);
        Assert.NotNull(returned.Message);
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_submitted_reply_keeps_the_source_thread()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage source = await _mail.DeliverAsync(account.Id, account.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        DraftId draft = await _mail.CreateDraftAsync(_mail.Reply(account, source, "<source@example.net>"));

        await _mail.WriteAsync(t => Drafts.MarkSubmitted(t, draft), ChangeOrigin.LocalAction);
        Assert.Equal((1L, 0L), _mail.ThreadCounts(source.Thread.Value));

        await _mail.WriteAsync(t => Drafts.ReturnToEditing(t, draft), ChangeOrigin.LocalAction);
        Assert.Equal(source.Thread.Value, _mail.Facts(draft).Thread);
        Assert.Equal((2L, 1L), _mail.ThreadCounts(source.Thread.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_sent_draft_is_deleted_or_becomes_an_immediately_deletable_tombstone_when_it_has_a_server_copy()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId plain = await _mail.CreateDraftAsync(_mail.NewMessage(account) with
        {
            Attachments = [new NewDraftAttachment("a.txt", "text/plain", DraftAttachmentSource.Paste) { ContentHash = TestMail.Hash(1), Size = 3 }],
        });
        DraftId synced = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<synced@example.com>"));
        StoredMessage server = await _mail.ServerCopyAsync(account, "<synced@example.com>", uid: 9);
        await _mail.RecordServerCopyAsync(synced, account.Drafts!.Value, 9);
        await _mail.WriteAsync(t =>
        {
            Drafts.MarkSubmitted(t, plain);
            Drafts.MarkSubmitted(t, synced);
        });
        Assert.False(_mail.MessageState(server.Id).Superseded);

        await _mail.WriteAsync(t =>
        {
            Drafts.CompleteSent(t, plain);
            Drafts.CompleteSent(t, synced);
            Drafts.CompleteSent(t, new DraftId(9999));
        });

        Assert.False(_mail.DraftExists(plain));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM draft_attachment WHERE draft_id = @id", new { id = plain.Value }));
        DraftFacts tombstone = _mail.Facts(synced);
        Assert.Equal("discarded", tombstone.State);
        Assert.Equal(MailFixture.Start.ToUnixTimeMilliseconds() - (long)DraftStore.UndoWindow.TotalMilliseconds, tombstone.DiscardedAt);
        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.False(await _mail.WriteAsync(t => Drafts.UndoDiscard(t, synced)));
        Assert.Empty(await _mail.WriteAsync(t => Drafts.PurgeExpiredDiscards(t)));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Switching_between_reply_and_reply_all_keeps_the_addresses_the_user_added()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage source = await _mail.DeliverAsync(
            account.Id, account.Inbox, TestMail.Message("<source@example.net>", to: [account.Address, "bob@example.org"], cc: ["carol@example.net"]), uid: 1);
        NewDraft reply = _mail.Reply(account, source, "<source@example.net>");
        reply = reply with
        {
            Addresses = new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []),
            Source = reply.Source! with { To = [new EmailAddress(null, account.Address), new EmailAddress(null, "bob@example.org")], Cc = [new EmailAddress(null, "carol@example.net")] },
        };
        DraftId draft = await _mail.CreateDraftAsync(reply);
        var me = MyAddresses.From([new SendingIdentity(_mail.AccountIdentity(account.Id), account.Id, account.Address, "Me", null, null, true, 0, 1)]);

        Assert.True(await _mail.WriteAsync(t => Drafts.ConvertReplyKind(t, draft, DraftKind.ReplyAll, me)));
        Assert.Equal(["alice@example.com", "bob@example.org", "carol@example.net"], await RecipientsAsync(draft));

        // 使用者自己加入 carol 之外的 dave，又加回 bob：轉回回覆時只去掉沒有被手動加入的 carol
        await SaveAsync(draft, 2, Content(account, "Re: Subject") with
        {
            Addresses = new DraftAddresses(
                [new EmailAddress(null, "alice@example.com")],
                [new EmailAddress(null, "carol@example.net"), new EmailAddress(null, "dave@example.com")],
                []),
        });
        await SaveAsync(draft, 3, Content(account, "Re: Subject") with
        {
            Addresses = new DraftAddresses(
                [new EmailAddress(null, "alice@example.com")],
                [new EmailAddress(null, "carol@example.net"), new EmailAddress(null, "dave@example.com"), new EmailAddress(null, "Bob@Example.org")],
                []),
        });
        Assert.True(await _mail.WriteAsync(t => Drafts.ConvertReplyKind(t, draft, DraftKind.Reply, me)));

        Assert.Equal(["alice@example.com", "dave@example.com", "Bob@Example.org"], await RecipientsAsync(draft));
        Assert.Equal("reply", _mail.Facts(draft).Kind);
        Assert.False(await _mail.WriteAsync(t => Drafts.ConvertReplyKind(t, draft, DraftKind.Reply, me)));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Attachments_take_the_size_limit_in_the_order_they_were_added()
    {
        TestAccount account = await _mail.ImapAsync();
        const long Ten = 10_000_000;
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account) with
        {
            Attachments =
            [
                new NewDraftAttachment("one.bin", "application/octet-stream", DraftAttachmentSource.Message) { Size = Ten, SourcePath = "one.bin" },
                new NewDraftAttachment("two.bin", "application/octet-stream", DraftAttachmentSource.Message) { Size = Ten, SourcePath = "two.bin" },
                new NewDraftAttachment("three.bin", "application/octet-stream", DraftAttachmentSource.Message) { Size = Ten, SourcePath = "three.bin" },
            ],
        });
        long[] ids = [.. _mail.Query<long>("SELECT id FROM draft_attachment WHERE draft_id = @id ORDER BY ordinal", new { id = draft.Value })];

        AttachmentCompletion[] results = await _mail.WriteAsync(t => new[]
        {
            DraftStore.CompleteAttachment(t, ids[0], TestMail.Hash(1), Ten),
            DraftStore.CompleteAttachment(t, ids[1], TestMail.Hash(2), Ten),
            DraftStore.CompleteAttachment(t, ids[2], TestMail.Hash(3), Ten),
            DraftStore.CompleteAttachment(t, ids[2], TestMail.Hash(3), Ten),
        });

        Assert.Equal([AttachmentCompletion.Ready, AttachmentCompletion.Ready, AttachmentCompletion.TooLarge, AttachmentCompletion.Gone], results);
        Assert.Equal(["ready", "ready", "failed"], _mail.Query<string>("SELECT state FROM draft_attachment WHERE draft_id = @id ORDER BY ordinal", new { id = draft.Value }));
        Assert.Equal("too_large", _mail.Scalar<string>("SELECT error_reason FROM draft_attachment WHERE id = @id", new { id = ids[2] }));
        Assert.Equal(2 * Ten, await _mail.WriteAsync(t => DraftStore.AttachmentBytes(t, draft)));
    }

    [Fact]
    public async Task Removing_retrying_and_adding_attachments_mark_the_draft_as_modified()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account) with
        {
            Attachments = [new NewDraftAttachment("lost.pdf", "application/pdf", DraftAttachmentSource.File) { SourcePath = "missing.pdf" }],
        });
        long attachment = _mail.Scalar<long>("SELECT id FROM draft_attachment WHERE draft_id = @id", new { id = draft.Value });
        await _mail.WriteAsync(t => DraftStore.FailAttachment(t, attachment, DraftAttachmentFailure.SourceUnavailable));
        Assert.Equal(1L, _mail.Facts(draft).Pristine);

        Assert.True(await _mail.WriteAsync(t => DraftStore.RetryAttachment(t, draft, attachment)));
        Assert.Equal(0L, _mail.Facts(draft).Pristine);
        Assert.False(await _mail.WriteAsync(t => DraftStore.RetryAttachment(t, draft, attachment)));
        Assert.True(await _mail.WriteAsync(t => DraftStore.RemoveAttachment(t, draft, attachment)));
        Assert.False(await _mail.WriteAsync(t => DraftStore.RemoveAttachment(t, draft, attachment)));
    }

    [Fact]
    public async Task Removing_the_account_removes_its_drafts_and_purging_a_source_keeps_the_draft()
    {
        TestAccount first = await _mail.ImapAsync("first@example.com");
        TestAccount second = await _mail.ImapAsync("second@example.com");
        DraftId removed = await _mail.CreateDraftAsync(_mail.NewMessage(first) with
        {
            Attachments = [new NewDraftAttachment("a.txt", "text/plain", DraftAttachmentSource.Paste) { ContentHash = TestMail.Hash(1), Size = 3 }],
        });
        StoredMessage source = await _mail.DeliverAsync(second.Id, second.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        DraftId kept = await _mail.CreateDraftAsync(_mail.Reply(second, source, "<source@example.net>"));

        await _mail.WriteAsync(t => _mail.Store.DeleteAccount(t, first.Id));
        await _mail.WriteAsync(t => _mail.Store.RemovePlacement(t, second.Inbox, 1, 1));
        await _mail.WriteAsync(t => _mail.Store.PurgeOrphans(t, second.Id, MailFixture.Start.AddYears(1), 10));

        Assert.False(_mail.DraftExists(removed));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM draft_attachment"));
        Assert.True(_mail.DraftExists(kept));
        Assert.Null(_mail.Query<long?>("SELECT source_message_id FROM draft WHERE id = @id", new { id = kept.Value }).Single());
        Assert.NotNull(_mail.Query<string?>("SELECT source_headers FROM draft WHERE id = @id", new { id = kept.Value }).Single());
        Assert.Equal((1L, 1L), _mail.ThreadCounts(source.Thread.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Replacing_the_Message_ID_changes_which_server_copies_are_superseded()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<old@example.com>"));
        StoredMessage oldCopy = await _mail.ServerCopyAsync(account, "<old@example.com>");
        StoredMessage newCopy = await _mail.ServerCopyAsync(account, "<new@example.com>");

        await _mail.WriteAsync(t => Drafts.ReplaceMessageId(t, draft, "<new@example.com>"));

        Assert.False(_mail.MessageState(oldCopy.Id).Superseded);
        Assert.True(_mail.MessageState(newCopy.Id).Superseded);
        Assert.Equal("new@example.com", _mail.Scalar<string>("SELECT header_message_id FROM message WHERE id = @id", new { id = _mail.Facts(draft).Message }));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Draft_attachment_content_is_never_cleaned_up_while_the_draft_exists()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var content = new ContentStore(ProfileLayout.Resolve(scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
            StoredContent stored = await content.WriteAsync("attachment"u8.ToArray(), TestContext.Current.CancellationToken);
            TestAccount account = await _mail.ImapAsync();
            DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account) with
            {
                Attachments = [new NewDraftAttachment("a.txt", "text/plain", DraftAttachmentSource.Paste) { ContentHash = stored.Hash.Value, Size = stored.Length }],
            });
            var source = new DraftAttachmentContentSource();

            // 下一次執行的清理（新的實例不記得這次寫入過什麼）
            var nextRun = new ContentStore(ProfileLayout.Resolve(scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
            ContentCleanupResult cleanup = await nextRun.CleanUpAsync([source], _mail.Storage, DateTimeOffset.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken);

            Assert.False(source.IsEvictable);
            Assert.Equal(0, cleanup.DeletedFiles);
            Assert.True(nextRun.TryOpenRead(stored.Hash, out Stream? stream));
            stream.Dispose();

            await _mail.WriteAsync(t => Drafts.Delete(t, draft));
            cleanup = await nextRun.CleanUpAsync([source], _mail.Storage, DateTimeOffset.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken);
            Assert.Equal(1, cleanup.DeletedFiles);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private Task<DraftSaveOutcome> SaveAsync(DraftId draft, long revision, DraftContent content, bool userModified = true) =>
        _mail.WriteAsync(t => Drafts.Save(t, draft, revision, content, userModified), ChangeOrigin.LocalAction);

    private DraftContent Content(TestAccount account, string subject) =>
        new(_mail.AccountIdentity(account.Id), new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []), subject, DraftFormat.Html, "{}", "<p>Hi</p>", "Hi");

    private async Task<List<string>> RecipientsAsync(DraftId draft)
    {
        DraftAddresses addresses = await _mail.Storage.ReadAsync(
            (connection, transaction) => DraftReader.ReadState(connection, transaction, draft)!.Addresses,
            TestContext.Current.CancellationToken);
        return [.. addresses.All.Select(a => a.Address)];
    }
}
