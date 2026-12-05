using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using AccountFacts = MailDesk.Core.Operations.AccountFacts;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts;

/// <summary>
/// 本機草稿郵件與被取代的伺服器副本：編輯中的草稿以一封有本機副本的郵件出現在草稿集合與所有郵件檢視、計入討論串的草稿數；
/// 伺服器上 Message-ID 相同的草稿郵件不出現在清單、計數與討論串內容，但不被當成孤兒清除；草稿提交或墓碑刪除之後，
/// 伺服器副本重新依一般規則計算。每個測試最後都以從頭計算核對。
/// </summary>
public sealed class LocalDraftMessageTests : IDisposable
{
    private readonly MailFixture _mail = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _mail.Dispose();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    [Fact]
    public async Task A_new_draft_is_a_read_draft_in_the_drafts_folder_and_the_all_mail_view_of_its_own_thread()
    {
        TestAccount account = await _mail.ImapAsync();

        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        DraftFacts facts = _mail.Facts(draft);
        var message = new MessageId(facts.Message!.Value);
        Assert.Equal($"d:{draft.Value}", _mail.Scalar<string>("SELECT identity_key FROM message WHERE id = @id", new { id = message.Value }));
        Assert.Equal((true, false, true, false, false), _mail.MessageState(message));
        Assert.Equal([account.AllMailView.Value, account.Drafts!.Value.Value], _mail.Memberships(new ThreadId(facts.Thread!.Value)).Keys.Order());
        Assert.Equal((1L, 1L), _mail.ThreadCounts(facts.Thread.Value));
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts.Value));
        Assert.Equal("Hello", _mail.Scalar<string>("SELECT subject FROM thread WHERE id = @id", new { id = facts.Thread.Value }));
        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM thread_reference WHERE thread_id = @id", new { id = facts.Thread.Value }));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Without_a_drafts_collection_the_local_copy_is_in_the_all_mail_view()
    {
        TestAccount account = await _mail.ImapAsync(withDrafts: false);

        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        long thread = _mail.Facts(draft).Thread!.Value;
        Assert.Equal([account.AllMailView.Value], _mail.Memberships(new ThreadId(thread)).Keys);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task In_an_account_that_uses_labels_the_local_copy_is_in_the_drafts_label()
    {
        TestAccount account = await _mail.GmailAsync();

        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        long thread = _mail.Facts(draft).Thread!.Value;
        Assert.Equal([account.AllMailView.Value, account.Drafts!.Value.Value], _mail.Memberships(new ThreadId(thread)).Keys.Order());
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_reply_draft_joins_the_source_thread_without_moving_it_in_the_inbox()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage source = await _mail.DeliverAsync(account.Id, account.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        long inboxLast = _mail.Memberships(source.Thread)[account.Inbox.Value].Last;
        _mail.Time.Advance(TimeSpan.FromHours(1));

        DraftId draft = await _mail.CreateDraftAsync(_mail.Reply(account, source, "<source@example.net>"));

        Assert.Equal(source.Thread.Value, _mail.Facts(draft).Thread);
        Assert.Equal((2L, 1L), _mail.ThreadCounts(source.Thread.Value));
        Dictionary<long, (long Count, long Unread, long Last)> memberships = _mail.Memberships(source.Thread);
        Assert.Equal((1L, 1L, inboxLast), memberships[account.Inbox.Value]);
        Assert.Equal(1L, memberships[account.Drafts!.Value.Value].Count);
        Assert.Equal(2L, memberships[account.AllMailView.Value].Count);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task The_local_draft_message_is_never_an_orphan_and_never_purged()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        ContentRelease purged = await _mail.WriteAsync(t => _mail.Store.PurgeOrphans(t, account.Id, MailFixture.Start.AddYears(1), 100));

        Assert.Equal(0, purged.MessageCount);
        Assert.False(_mail.MessageState(new MessageId(_mail.Facts(draft).Message!.Value)).Orphan);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_server_copy_with_the_draft_Message_ID_is_left_out_of_lists_counts_and_thread_content_but_kept()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));

        StoredMessage server = await _mail.ServerCopyAsync(account, "<same@example.com>");

        Assert.Equal((true, false, true, true, false), _mail.MessageState(server.Id));
        Assert.Empty(_mail.Memberships(server.Thread));
        Assert.Equal((0L, 0L), _mail.ThreadCounts(server.Thread.Value));
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts!.Value));
        Assert.Null(await ThreadReader().GetThreadAsync(server.Thread, Token));

        ContentRelease purged = await _mail.WriteAsync(t => _mail.Store.PurgeOrphans(t, account.Id, MailFixture.Start.AddYears(1), 100));
        Assert.Equal(0, purged.MessageCount);
        Assert.Equal(1L, _mail.Scalar<long>("SELECT count(*) FROM placement WHERE message_id = @id", new { id = server.Id.Value }));
        Assert.Equal("editing", _mail.Facts(draft).State);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_server_copy_of_a_reply_draft_is_left_out_of_the_source_thread_content()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage source = await _mail.DeliverAsync(account.Id, account.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        DraftId draft = await _mail.CreateDraftAsync(_mail.Reply(account, source, "<source@example.net>") with { MessageIdHeader = "<reply@example.com>" });

        StoredMessage server = await _mail.WriteAsync(t =>
        {
            IncomingMessage copy = TestMail.Message("<reply@example.com>", subject: "Re: Subject", from: account.Address, inReplyTo: ["<source@example.net>"], references: ["<source@example.net>"]);
            StoredMessage stored = _mail.Store.WriteMessage(t, account.Id, copy);
            _mail.Store.UpsertPlacement(t, stored.Id, account.Drafts!.Value, 1, 70, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
            return stored;
        });

        Assert.Equal(source.Thread, server.Thread);
        ThreadContent content = (await ThreadReader().GetThreadAsync(source.Thread, Token))!;
        Assert.Equal([source.Id.Value, _mail.Facts(draft).Message!.Value], content.Messages.Select(m => m.Id.Value));
        Assert.Equal(new DraftId?[] { null, draft }, content.Messages.Select(m => m.Draft));
        Assert.Equal((2L, 1L), _mail.ThreadCounts(source.Thread.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_server_copy_that_is_not_a_draft_is_not_superseded()
    {
        TestAccount account = await _mail.ImapAsync();
        await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));

        StoredMessage sent = await _mail.ServerCopyAsync(account, "<same@example.com>", asDraft: false);

        Assert.False(_mail.MessageState(sent.Id).Superseded);
        Assert.Contains(account.Sent!.Value.Value, _mail.Memberships(sent.Thread).Keys);
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_submitted_draft_keeps_its_server_copy_hidden_and_so_does_the_draft_returned_to_editing()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));
        StoredMessage server = await _mail.ServerCopyAsync(account, "<same@example.com>");

        await _mail.WriteAsync(t => _mail.Drafts.MarkSubmitted(t, draft), ChangeOrigin.LocalAction);

        // 倒數與延後寄送期間，伺服器上的同一份草稿不在清單中重新出現
        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.Empty(_mail.Memberships(server.Thread));
        Assert.Equal((0L, 0L), _mail.Counts(account.Drafts!.Value));
        _mail.AssertConsistent();

        await _mail.WriteAsync(t => _mail.Drafts.ReturnToEditing(t, draft), ChangeOrigin.LocalAction);

        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.Empty(_mail.Memberships(server.Thread));
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_sent_draft_without_a_server_copy_record_stops_hiding_the_copy_when_it_is_deleted()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));
        StoredMessage server = await _mail.ServerCopyAsync(account, "<same@example.com>");
        await _mail.WriteAsync(t => _mail.Drafts.MarkSubmitted(t, draft), ChangeOrigin.LocalAction);
        Assert.True(_mail.MessageState(server.Id).Superseded);

        // 草稿沒有記錄伺服器副本，所以提交成功時直接刪除；伺服器上那份不屬於任何草稿的郵件照常顯示
        await _mail.WriteAsync(t => _mail.Drafts.CompleteSent(t, draft), ChangeOrigin.LocalAction);

        Assert.False(_mail.DraftExists(draft));
        Assert.False(_mail.MessageState(server.Id).Superseded);
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts!.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task A_discarded_draft_keeps_superseding_until_it_is_deleted()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account, "<same@example.com>"));
        StoredMessage server = await _mail.ServerCopyAsync(account, "<same@example.com>");

        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, draft), ChangeOrigin.LocalAction);

        Assert.True(_mail.MessageState(server.Id).Superseded);
        Assert.Equal((0L, 0L), _mail.Counts(account.Drafts!.Value));
        _mail.AssertConsistent();

        _mail.Time.Advance(DraftStore.UndoWindow);
        await _mail.WriteAsync(t => _mail.Drafts.PurgeExpiredDiscards(t), ChangeOrigin.LocalAction);

        Assert.False(_mail.DraftExists(draft));
        Assert.False(_mail.MessageState(server.Id).Superseded);
        Assert.Equal((1L, 0L), _mail.Counts(account.Drafts.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task When_a_drafts_folder_appears_the_local_copy_moves_into_it()
    {
        TestAccount account = await _mail.ImapAsync(withDrafts: false);
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        long thread = _mail.Facts(draft).Thread!.Value;

        FolderId drafts = await _mail.CollectionAsync(account.Id, "Drafts", CollectionRole.Drafts);

        Assert.Equal([account.AllMailView.Value, drafts.Value], _mail.Memberships(new ThreadId(thread)).Keys.Order());
        ThreadChange change = Assert.Single(_mail.LastChanges.Threads, c => c.Thread.Value == thread);
        Assert.Equal([account.AllMailView.Value], change.Before.Select(f => f.Value));
        Assert.Equal([account.AllMailView.Value, drafts.Value], change.After.Select(f => f.Value).Order());
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task When_the_drafts_folder_is_deleted_the_local_copy_moves_to_the_all_mail_view()
    {
        TestAccount account = await _mail.ImapAsync();
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));
        long thread = _mail.Facts(draft).Thread!.Value;

        await _mail.WriteAsync(t => _mail.Store.DeleteCollection(t, account.Drafts!.Value));

        Assert.Equal([account.AllMailView.Value], _mail.Memberships(new ThreadId(thread)).Keys);
        ThreadChange change = Assert.Single(_mail.LastChanges.Threads, c => c.Thread.Value == thread);
        Assert.Contains(account.Drafts!.Value, change.Before);
        Assert.Equal([account.AllMailView.Value], change.After.Select(f => f.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Assigning_the_drafts_role_to_another_folder_moves_the_local_copy()
    {
        TestAccount account = await _mail.ImapAsync();
        FolderId other = await _mail.CollectionAsync(account.Id, "Entwürfe");
        DraftId draft = await _mail.CreateDraftAsync(_mail.NewMessage(account));

        await _mail.WriteAsync(t => _mail.Store.AssignRole(t, other, CollectionRole.Drafts));

        Assert.Equal([account.AllMailView.Value, other.Value], _mail.Memberships(new ThreadId(_mail.Facts(draft).Thread!.Value)).Keys.Order());
        Assert.Equal((0L, 0L), _mail.Counts(account.Drafts!.Value));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Operations_never_see_a_copy_of_the_local_draft_message()
    {
        TestAccount account = await _mail.ImapAsync();
        StoredMessage source = await _mail.DeliverAsync(account.Id, account.Inbox, TestMail.Message("<source@example.net>"), uid: 1);
        DraftId draft = await _mail.CreateDraftAsync(_mail.Reply(account, source, "<source@example.net>"));
        var planner = new CapturingPlanner();
        var operations = new MailOperations(_mail.Storage, _mail.Operations, planner);

        await operations.PerformAsync(new MailAction(MailActionKind.MarkRead), new MailboxView(MailboxViewKind.UnifiedInbox), [source.Thread], OperationSource.User, Token);

        MessageFacts local = Assert.Single(Assert.Single(planner.Threads).Messages, m => m.Id.Value == _mail.Facts(draft).Message);
        Assert.True(local.IsDraft);
        Assert.Empty(local.Copies);
    }

    private StorageThreadReader ThreadReader()
    {
        Directory.CreateDirectory(_scratch);
        var content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        return new StorageThreadReader(_mail.Storage, _mail.Storage, _mail.Store, content, NullLogger<StorageThreadReader>.Instance);
    }

    /// <summary>記下策略看到的事實，不產生任何操作。</summary>
    private sealed class CapturingPlanner : IMailActionPlanner
    {
        public IReadOnlyList<ThreadFacts> Threads { get; private set; } = [];

        public OperationPlan Plan(MailAction action, MailboxView view, IReadOnlyList<ThreadFacts> threads, IReadOnlyDictionary<AccountId, AccountFacts> accounts)
        {
            Threads = threads;
            return new OperationPlan([], [], [.. threads.Select(t => t.Id)], []);
        }
    }
}
