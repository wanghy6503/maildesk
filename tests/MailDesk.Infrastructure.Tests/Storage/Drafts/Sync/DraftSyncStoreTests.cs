using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts.Sync;

/// <summary>
/// 草稿同步的讀取與寫入：草稿資料夾、已確認狀態中的草稿副本與記錄的副本的情形、上傳與核對的每個轉換、
/// 失敗的重試、不支援的帳號、墓碑的生命週期、採用其他用戶端的版本，以及下一個到期時間。
/// </summary>
public sealed class DraftSyncStoreTests : IDisposable
{
    private readonly MailFixture _mail = new();

    public DraftSyncStoreTests() => Store = new DraftSyncStore(_mail.Drafts, _mail.Time);

    private DraftSyncStore Store { get; }

    public void Dispose() => _mail.Dispose();

    [Fact]
    public async Task The_drafts_mailbox_is_the_drafts_folder_or_for_labels_the_drafts_label_with_copies_in_all_mail()
    {
        TestAccount imap = await _mail.ImapAsync("me@example.com");
        TestAccount none = await _mail.ImapAsync("none@example.com", withDrafts: false);
        TestAccount gmail = await _mail.GmailAsync();

        Assert.Equal(new DraftsMailbox(imap.Drafts!.Value, "Drafts", false, imap.Drafts.Value), Mailbox(imap));
        Assert.Null(Mailbox(none));
        Assert.Equal(new DraftsMailbox(gmail.Drafts!.Value, "[Gmail]/Drafts", true, gmail.All!.Value), Mailbox(gmail));
    }

    [Fact]
    public async Task Server_copies_are_drafts_in_the_drafts_folder_with_the_same_message_id_and_not_sent_messages_or_local_drafts()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));
        StoredMessage copy = await _mail.ServerCopyAsync(account, "<same@example.com>", uid: 11);
        await _mail.ServerCopyAsync(account, "<same@example.com>", asDraft: false, uid: 12);
        await _mail.ServerCopyAsync(account, "<other@example.com>", uid: 13);

        IReadOnlyList<ServerDraftCopy> copies = Copies(account, "same@example.com");

        ServerDraftCopy only = Assert.Single(copies);
        Assert.Equal((copy.Id, account.Drafts!.Value, 1L, 11L, (string?)null), (only.Message, only.Folder, only.UidValidity, only.Uid, only.GmailMessageId));
        Assert.NotEqual(_mail.Facts(draft).Message, only.Message.Value);
    }

    [Fact]
    public async Task Gmail_server_copies_are_messages_in_all_mail_that_carry_the_drafts_label()
    {
        TestAccount account = await _mail.GmailAsync();
        StoredMessage labelled = await _mail.ServerCopyAsync(account, "<same@example.com>", uid: 40);
        await _mail.ServerCopyAsync(account, "<same@example.com>", asDraft: false, uid: 41);

        ServerDraftCopy only = Assert.Single(Copies(account, "same@example.com"));

        Assert.Equal((labelled.Id, account.All!.Value, 40L), (only.Message, only.Folder, only.Uid));
        Assert.Equal(GmailId(labelled.Id), only.GmailMessageId);
    }

    [Fact]
    public async Task A_recorded_copy_is_gone_only_when_the_synced_range_covers_its_uid_in_the_same_generation()
    {
        TestAccount account = await _mail.ImapAsync();
        FolderId drafts = account.Drafts!.Value;
        await _mail.ServerCopyAsync(account, "<present@example.com>", uid: 5);
        await CheckpointAsync(drafts, uidValidity: 1, uidNext: 10);

        Assert.Equal(RecordedCopyState.Present, Recorded(account, new RecordedCopy(drafts, 1, 5, null)));
        Assert.Equal(RecordedCopyState.Gone, Recorded(account, new RecordedCopy(drafts, 1, 7, null)));
        Assert.Equal(RecordedCopyState.Unknown, Recorded(account, new RecordedCopy(drafts, 1, 10, null)));
        Assert.Equal(RecordedCopyState.Invalid, Recorded(account, new RecordedCopy(drafts, 2, 5, null)));
        Assert.Equal(RecordedCopyState.Invalid, Recorded(account, new RecordedCopy(null, 1, 5, null)));
        Assert.Equal(RecordedCopyState.None, Recorded(account, null));
        Assert.True(Present(account, new RecordedCopy(drafts, 1, 5, null)));
        Assert.False(Present(account, new RecordedCopy(drafts, 1, 7, null)));
    }

    [Fact]
    public async Task A_gmail_recorded_copy_is_found_by_its_message_id_and_gone_once_it_lost_the_drafts_label()
    {
        TestAccount account = await _mail.GmailAsync();
        StoredMessage copy = await _mail.ServerCopyAsync(account, "<g@example.com>", uid: 70);
        string gmail = GmailId(copy.Id)!;
        var record = new RecordedCopy(account.Drafts, 3, 900, gmail);

        Assert.Equal(RecordedCopyState.Present, Recorded(account, record));
        Assert.Equal(RecordedCopyState.Unknown, Recorded(account, record with { GmailMessageId = "1" }));

        await _mail.WriteAsync(t => _mail.Store.SetLabels(t, copy.Id, []));

        Assert.Equal(RecordedCopyState.Gone, Recorded(account, record));
        Assert.False(Present(account, record));
    }

    [Fact]
    public async Task An_upload_records_the_new_copy_and_hands_the_previous_copy_to_an_immediately_due_tombstone()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await ModifiedDraftAsync(account, "<up@example.com>");
        StoredMessage previous = await _mail.ServerCopyAsync(account, "<up@example.com>", uid: 3);
        await RecordAsync(draft, account.Drafts!.Value, 3, synced: 1);
        long revision = Row(draft).Revision;

        Assert.False(await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, draft, revision - 1)));
        Assert.True(await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, draft, revision)));
        Assert.Equal(("uploading", (long?)revision), (Row(draft).RemoteState, Row(draft).UploadingRevision));
        UploadBinding binding = await _mail.WriteAsync(t => Store.CompleteUpload(t, draft, account.Id, "up@example.com", revision, new DraftRemoteCopy(account.Drafts.Value, 1, 8, null)));

        DraftSyncRow uploaded = Row(draft);
        Assert.Equal(UploadBinding.Draft, binding);
        Assert.Equal(("synced", revision, (long?)null), (uploaded.RemoteState, uploaded.SyncedRevision, uploaded.UploadingRevision));
        Assert.Equal(new RecordedCopy(account.Drafts, 1, 8, null), uploaded.Record);
        DraftSyncRow tombstone = Assert.Single(Rows(account), row => row.IsTombstone);
        Assert.Equal(("up@example.com", 0L, new RecordedCopy(account.Drafts, 1, 3, null)), (tombstone.Header, tombstone.Revision, tombstone.Record));
        Assert.Equal(MailFixture.Start.ToUnixTimeMilliseconds() - (long)DraftStore.UndoWindow.TotalMilliseconds, tombstone.DiscardedAt);
        Assert.True(_mail.MessageState(previous.Id).Superseded);
        Assert.False(await _mail.WriteAsync(t => _mail.Drafts.UndoDiscard(t, tombstone.Id)));
        Assert.Empty(await _mail.WriteAsync(t => _mail.Drafts.PurgeExpiredDiscards(t)));
        Assert.Equal(DraftServerState.Synced, State(draft).Server.State);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task An_upload_finished_after_the_draft_moved_to_another_account_is_recorded_by_the_tombstone_that_took_over()
    {
        TestAccount first = await _mail.ImapAsync("first@example.com");
        TestAccount second = await _mail.ImapAsync("second@example.com");
        DraftId draft = await ModifiedDraftAsync(first, "<moving@example.com>");
        long revision = Row(draft).Revision;
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, draft, revision));

        // 上傳期間改用另一個帳號的身分：原帳號的上傳由一份墓碑接手
        await _mail.WriteAsync(t => _mail.Drafts.Save(t, draft, revision, Content(second.Id, "Moved"), true), ChangeOrigin.LocalAction);
        UploadBinding binding = await _mail.WriteAsync(t => Store.CompleteUpload(t, draft, first.Id, "moving@example.com", revision, new DraftRemoteCopy(first.Drafts!.Value, 1, 30, null)));

        Assert.Equal(UploadBinding.Tombstone, binding);
        DraftSyncRow heir = Assert.Single(Rows(first), row => row.IsTombstone);
        Assert.Equal(("synced", new RecordedCopy(first.Drafts, 1, 30, null)), (heir.RemoteState, heir.Record));
        Assert.Equal(("local", (RecordedCopy?)null), (Row(draft).RemoteState, Row(draft).Record));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task An_upload_nobody_waits_for_any_more_is_handed_to_a_new_tombstone_so_no_copy_is_left_behind()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await ModifiedDraftAsync(account, "<gone@example.com>");
        long revision = Row(draft).Revision;
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, draft, revision));
        await _mail.WriteAsync(t => _mail.Drafts.Delete(t, draft));

        UploadBinding binding = await _mail.WriteAsync(t => Store.CompleteUpload(t, draft, account.Id, "gone@example.com", revision, new DraftRemoteCopy(account.Drafts!.Value, 1, 31, null)));

        Assert.Equal(UploadBinding.Orphan, binding);
        DraftSyncRow tombstone = Assert.Single(Rows(account));
        Assert.Equal((true, new RecordedCopy(account.Drafts, 1, 31, null)), (tombstone.IsTombstone, tombstone.Record));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task An_upload_that_did_not_happen_returns_to_the_previous_state_and_a_failed_one_is_retried_later()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId plain = await ModifiedDraftAsync(account, "<plain@example.com>");
        DraftId recorded = await ModifiedDraftAsync(account, "<recorded@example.com>");
        await RecordAsync(recorded, account.Drafts!.Value, 4, synced: 1);
        long plainRevision = Row(plain).Revision;
        long recordedRevision = Row(recorded).Revision;
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, plain, plainRevision) && DraftSyncStore.BeginUpload(t, recorded, recordedRevision));

        Assert.True(await _mail.WriteAsync(t => DraftSyncStore.AbandonUpload(t, plain, plainRevision)));
        Assert.True(await _mail.WriteAsync(t => DraftSyncStore.AbandonUpload(t, recorded, recordedRevision)));
        Assert.Equal(("local", "synced"), (Row(plain).RemoteState, Row(recorded).RemoteState));

        var failure = new DraftSyncFailure("Server", "ServerFailure");
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, plain, plainRevision));
        Assert.True(await _mail.WriteAsync(t => Store.FailUpload(t, plain, plainRevision, failure)));
        Assert.Equal(("failed", 1, MailFixture.Start.AddMinutes(1).ToUnixTimeMilliseconds()), (Row(plain).RemoteState, Row(plain).Attempts, Row(plain).NextAttemptAt));
        Assert.Equal(new DraftServerStatus(DraftServerState.Failed, "Server", "ServerFailure"), State(plain).Server);

        // 重試的時間到了才再開始；第二次失敗等 5 分鐘
        _mail.Time.Advance(TimeSpan.FromMinutes(1));
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, plain, plainRevision));
        await _mail.WriteAsync(t => Store.FailUpload(t, plain, plainRevision, failure));
        Assert.Equal((2, _mail.Time.Now.AddMinutes(5).ToUnixTimeMilliseconds()), (Row(plain).Attempts, Row(plain).NextAttemptAt));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Reconciling_binds_the_first_copy_of_the_revision_and_hands_duplicates_to_tombstones_or_returns_when_none_is_found()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId found = await ModifiedDraftAsync(account, "<found@example.com>");
        DraftId missing = await ModifiedDraftAsync(account, "<missing@example.com>");
        long revision = Row(found).Revision;
        long missingRevision = Row(missing).Revision;
        await _mail.WriteAsync(t => DraftSyncStore.BeginUpload(t, found, revision) && DraftSyncStore.BeginUpload(t, missing, missingRevision));

        await _mail.WriteAsync(t => Store.CompleteReconcile(t, found, revision, [new DraftRemoteCopy(account.Drafts!.Value, 1, 50, null), new DraftRemoteCopy(account.Drafts.Value, 1, 51, null)]));
        await _mail.WriteAsync(t => Store.CompleteReconcile(t, missing, missingRevision, []));

        Assert.Equal(("synced", revision, new RecordedCopy(account.Drafts, 1, 50, null)), (Row(found).RemoteState, Row(found).SyncedRevision, Row(found).Record));
        DraftSyncRow duplicate = Assert.Single(Rows(account), row => row.IsTombstone);
        Assert.Equal(new RecordedCopy(account.Drafts, 1, 51, null), duplicate.Record);
        Assert.Equal(("local", (long?)null), (Row(missing).RemoteState, Row(missing).UploadingRevision));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Clearing_a_record_needs_the_record_to_be_unchanged_and_makes_the_draft_upload_again()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await ModifiedDraftAsync(account, "<clear@example.com>");
        await RecordAsync(draft, account.Drafts!.Value, 6, synced: 2);

        Assert.False(await _mail.WriteAsync(t => DraftSyncStore.ClearRecord(t, draft, new RecordedCopy(account.Drafts, 1, 7, null))));
        Assert.True(await _mail.WriteAsync(t => DraftSyncStore.ClearRecord(t, draft, new RecordedCopy(account.Drafts, 1, 6, null))));

        DraftSyncRow cleared = Row(draft);
        Assert.Equal(("local", 0L, (RecordedCopy?)null), (cleared.RemoteState, cleared.SyncedRevision, cleared.Record));
        Assert.True(DraftSyncRules.IsUploadDue(cleared, _mail.Time.Now));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Without_a_drafts_folder_new_drafts_are_kept_only_here_until_the_account_supports_sync_again()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId local = await ModifiedDraftAsync(account, "<local@example.com>");
        DraftId synced = await ModifiedDraftAsync(account, "<synced@example.com>");
        await RecordAsync(synced, account.Drafts!.Value, 9, synced: 2);

        Assert.Equal(1, await _mail.WriteAsync(t => DraftSyncStore.MarkUnsupported(t, account.Id)));
        Assert.Equal((DraftServerState.LocalOnly, "synced"), (State(local).Server.State, Row(synced).RemoteState));
        Assert.Equal(0, await _mail.WriteAsync(t => DraftSyncStore.MarkUnsupported(t, account.Id)));

        Assert.Equal(1, await _mail.WriteAsync(t => DraftSyncStore.MarkSupported(t, account.Id)));
        Assert.Equal(("local", DraftServerState.Pending), (Row(local).RemoteState, State(local).Server.State));
    }

    [Fact]
    public async Task A_tombstone_records_its_deletion_failures_and_is_deleted_with_its_attachments_when_done()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<bin@example.com>") with
        {
            Attachments = [new NewDraftAttachment("a.txt", "text/plain", DraftAttachmentSource.Paste) { ContentHash = TestMail.Hash(3), Size = 3 }],
        });
        await RecordAsync(draft, account.Drafts!.Value, 2, synced: 1);
        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, draft), ChangeOrigin.LocalAction);

        Assert.True(await _mail.WriteAsync(t => Store.RecordFailure(t, draft, new DraftSyncFailure("Server", "ServerFailure"))));
        Assert.Equal((1, MailFixture.Start.AddMinutes(1).ToUnixTimeMilliseconds()), (Row(draft).Attempts, Row(draft).NextAttemptAt));
        Assert.True(await _mail.WriteAsync(t => Store.RecordTombstoneDeleted(t, draft)));
        Assert.Equal(((int)0, MailFixture.Start.ToUnixTimeMilliseconds()), (Row(draft).Attempts, Row(draft).RemoteDeletedAt!.Value));
        Assert.True(await _mail.WriteAsync(t => DraftSyncStore.ResetTombstoneDeletion(t, draft)));
        Assert.Null(Row(draft).RemoteDeletedAt);

        Assert.True(await _mail.WriteAsync(t => Store.CompleteTombstone(t, draft)));
        Assert.False(_mail.DraftExists(draft));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM draft_attachment"));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Only_a_tombstone_is_completed_and_only_an_editing_draft_is_deleted_for_another_clients_deletion()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId editing = await ModifiedDraftAsync(account, "<e@example.com>");
        DraftId submitted = await ModifiedDraftAsync(account, "<s@example.com>");
        await _mail.WriteAsync(t => _mail.Drafts.MarkSubmitted(t, submitted), ChangeOrigin.LocalAction);

        Assert.False(await _mail.WriteAsync(t => Store.CompleteTombstone(t, editing)));
        Assert.False(await _mail.WriteAsync(t => Store.DeleteDraft(t, submitted)));
        Assert.True(await _mail.WriteAsync(t => Store.DeleteDraft(t, editing)));
        Assert.False(_mail.DraftExists(editing));
        Assert.True(_mail.DraftExists(submitted));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Adopting_another_clients_version_replaces_the_content_and_records_its_copy_as_synced()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<adopt@example.com>") with
        {
            Attachments = [new NewDraftAttachment("old.txt", "text/plain", DraftAttachmentSource.Paste) { ContentHash = TestMail.Hash(1), Size = 3 }],
        });
        StoredMessage copy = await _mail.ServerCopyAsync(account, "<adopt@example.com>", uid: 20);
        long revision = Row(draft).Revision;
        var content = new ImportedDraftContent(
            _mail.AccountIdentity(account.Id),
            new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], [new EmailAddress(null, "hidden@example.net")]),
            "Edited elsewhere",
            DraftFormat.Html,
            "<p>From the other client</p>",
            "<p>From the other client</p>",
            "From the other client")
        {
            Attachments = [new NewDraftAttachment("new.txt", "text/plain", DraftAttachmentSource.Message) { ContentHash = TestMail.Hash(2), Size = 5, SourceMessage = copy.Id, SourceSection = "2" }],
        };

        Assert.True(await _mail.WriteAsync(t => _mail.Drafts.AdoptServerVersion(t, draft, content, new DraftRemoteCopy(account.Drafts!.Value, 1, 20, null))));

        DraftEditState state = State(draft);
        Assert.Equal(("Edited elsewhere", revision + 1, DraftServerState.Synced), (state.Subject, state.Revision, state.Server.State));
        Assert.Equal(["bob@example.org", "hidden@example.net"], state.Addresses.All.Select(a => a.Address));
        Assert.Null(state.Document);
        Assert.Equal("<p>From the other client</p>", state.ImportHtml);
        Assert.Equal("new.txt", Assert.Single(state.Attachments).FileName);
        Assert.Equal(new RecordedCopy(account.Drafts, 1, 20, null), Row(draft).Record);
        Assert.True(_mail.MessageState(copy.Id).Superseded);
        Assert.Equal("From the other client", _mail.Scalar<string>("SELECT snippet FROM message WHERE id = @id", new { id = state.LocalMessage!.Value.Value }));
        _mail.AssertConsistent();

        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, draft), ChangeOrigin.LocalAction);
        Assert.False(await _mail.WriteAsync(t => _mail.Drafts.AdoptServerVersion(t, draft, content, new DraftRemoteCopy(account.Drafts!.Value, 1, 20, null))));
    }

    [Fact]
    public async Task A_conflict_copy_starts_modified_unsynced_with_its_imported_body_and_its_source()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId original = await ModifiedDraftAsync(account, "<original@example.com>");

        DraftId conflict = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<conflict@example.com>") with
        {
            ConflictOf = original,
            IsPristine = false,
            ImportHtml = "<p>Theirs</p>",
            BodyHtml = "<p>Theirs</p>",
            BodyText = "Theirs",
        });

        DraftEditState state = State(conflict);
        Assert.Equal((original, false, DraftServerState.Pending), (state.ConflictOf, state.IsPristine, state.Server.State));
        Assert.Equal(("<p>Theirs</p>", "Theirs"), (state.BodyHtml, state.BodyText));
        Assert.True(DraftSyncRules.IsUploadDue(Row(conflict), _mail.Time.Now));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task The_next_due_time_is_the_earliest_quiet_upload_retry_or_tombstone_still_in_the_future()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId open = await ModifiedDraftAsync(account, "<open@example.com>");
        await _mail.WriteAsync(t => DraftStore.Open(t, open));
        Assert.Equal(MailFixture.Start + DraftSyncRules.QuietPeriod, NextDue(account));

        DraftId discarded = await ModifiedDraftAsync(account, "<discarded@example.com>");
        await RecordAsync(discarded, account.Drafts!.Value, 3, synced: 1);
        _mail.Time.Advance(TimeSpan.FromSeconds(25));
        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, discarded), ChangeOrigin.LocalAction);
        Assert.Equal(MailFixture.Start + DraftSyncRules.QuietPeriod, NextDue(account));

        // 上傳的等待已經到期（不再算），墓碑的復原時間還沒過
        _mail.Time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(MailFixture.Start + TimeSpan.FromSeconds(35), NextDue(account));
        _mail.Time.Advance(TimeSpan.FromSeconds(10));
        Assert.Null(NextDue(account));
    }

    [Fact]
    public async Task Closing_a_compose_view_is_published_to_subscribers_of_all_drafts_but_not_to_watchers()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await ModifiedDraftAsync(account, "<closing@example.com>");
        var feed = new DraftChangeFeed(Microsoft.Extensions.Logging.Abstractions.NullLogger<DraftChangeFeed>.Instance);
        var all = new List<IReadOnlyDictionary<DraftId, DraftChangeKinds>>();
        var watched = new List<DraftChangeKinds>();
        using IDisposable subscription = feed.SubscribeAll(all.Add);
        using IDisposable watcher = feed.Watch(draft, watched.Add);

        IReadOnlyDictionary<DraftId, DraftChangeKinds> changes = await _mail.WriteAsync(
            t =>
            {
                _mail.Drafts.Close(t, draft);
                return DraftStore.Changes(t).Snapshot();
            },
            ChangeOrigin.LocalAction);
        feed.Publish(changes);

        Assert.Equal(DraftChangeKinds.None, Assert.Single(all).Single().Value);
        Assert.Empty(watched);
    }

    private async Task<DraftId> ModifiedDraftAsync(TestAccount account, string messageId)
    {
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, messageId));
        await _mail.WriteAsync(t => _mail.Drafts.Save(t, draft, 1, Content(account.Id, "Edited"), userModified: true), ChangeOrigin.LocalAction);
        return draft;
    }

    private DraftContent Content(AccountId account, string subject) =>
        new(_mail.AccountIdentity(account), new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []), subject, DraftFormat.Html, "{}", "<p>Hi</p>", "Hi");

    private Task<int> RecordAsync(DraftId draft, FolderId folder, long uid, long synced) =>
        _mail.WriteAsync(t => t.Connection.Execute(
            """
            UPDATE draft SET remote_folder_id = @folder, remote_uid_validity = 1, remote_uid = @uid, remote_state = 'synced', synced_revision = @synced
            WHERE id = @id
            """,
            new { folder = folder.Value, uid, synced, id = draft.Value },
            t.Transaction));

    private Task CheckpointAsync(FolderId folder, uint uidValidity, uint uidNext) =>
        _mail.WriteAsync(t => SyncCheckpointStore.Write(t, folder, new SyncCheckpoint(uidValidity, uidNext, 1, null, null)));

    private DraftsMailbox? Mailbox(TestAccount account) =>
        Read((connection, transaction) => DraftSyncStore.ReadMailbox(connection, transaction, account.Id));

    private IReadOnlyList<ServerDraftCopy> Copies(TestAccount account, string header) =>
        Read((connection, transaction) => DraftSyncStore.ReadServerCopies(connection, transaction, account.Id, DraftSyncStore.ReadMailbox(connection, transaction, account.Id)!, header));

    private RecordedCopyState Recorded(TestAccount account, RecordedCopy? record) =>
        Read((connection, transaction) => DraftSyncStore.ReadRecordedState(connection, transaction, account.Id, DraftSyncStore.ReadMailbox(connection, transaction, account.Id)!, record));

    private bool Present(TestAccount account, RecordedCopy record) =>
        Read((connection, transaction) => DraftSyncStore.IsRecordedCopyPresent(connection, transaction, account.Id, DraftSyncStore.ReadMailbox(connection, transaction, account.Id)!, record));

    private DateTimeOffset? NextDue(TestAccount account) =>
        Read((connection, transaction) => DraftSyncStore.ReadNextDueAt(connection, transaction, account.Id, _mail.Time.Now));

    private DraftSyncRow Row(DraftId draft) =>
        Read((connection, transaction) => DraftSyncStore.ReadRow(connection, transaction, draft))!;

    private IReadOnlyList<DraftSyncRow> Rows(TestAccount account) =>
        Read((connection, transaction) => DraftSyncStore.ReadRows(connection, transaction, account.Id));

    private DraftEditState State(DraftId draft) =>
        Read((connection, transaction) => DraftReader.ReadState(connection, transaction, draft))!;

    private string? GmailId(MessageId message) =>
        _mail.Scalar<string>("SELECT substr(identity_key, 4) FROM message WHERE id = @id", new { id = message.Value });

    private T Read<T>(Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, T> query) =>
        _mail.Storage.ReadAsync(query, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
}
