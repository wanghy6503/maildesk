using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 檢視描述解析為集合、篩選套用在成員關係列上、顯示欄位的來源，以及以排序鍵為界的分頁。
/// </summary>
public sealed class ThreadListViewTests : IDisposable
{
    private readonly ListFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_unified_inbox_merges_every_account_inbox_by_last_activity_and_then_by_larger_thread_id()
    {
        (AccountId a, FolderId aInbox) = await AccountAsync("a@example.com");
        (AccountId b, FolderId bInbox) = await AccountAsync("b@example.com");
        FolderId archive = await _fixture.Mail.CollectionAsync(a, "Archive", CollectionRole.Archive);
        StoredMessage a1 = await _fixture.DeliverAsync(a, aInbox, "a1", 1);
        StoredMessage a3 = await _fixture.DeliverAsync(a, aInbox, "a3", 3);
        StoredMessage a5 = await _fixture.DeliverAsync(a, aInbox, "a5", 5);
        StoredMessage b2 = await _fixture.DeliverAsync(b, bInbox, "b2", 2);
        StoredMessage b4 = await _fixture.DeliverAsync(b, bInbox, "b4", 4);
        StoredMessage b5 = await _fixture.DeliverAsync(b, bInbox, "b5", 5);
        await _fixture.DeliverAsync(a, archive, "archived", 6);

        using IThreadListQuery query = _fixture.Source.Open(new MailboxView(MailboxViewKind.UnifiedInbox));
        ThreadListPage first = await query.LoadMoreAsync(3, TestContext.Current.CancellationToken);
        ThreadListPage second = await query.LoadMoreAsync(3, TestContext.Current.CancellationToken);
        ThreadListPage third = await query.LoadMoreAsync(3, TestContext.Current.CancellationToken);

        // b5 與 a5 同時：b5 的討論串後建立，識別碼較大，排在前面
        Assert.Equal([b5.Thread, a5.Thread, b4.Thread], first.Items.Select(i => i.Id));
        Assert.True(first.HasMore);
        Assert.Equal([a3.Thread, b2.Thread, a1.Thread], second.Items.Select(i => i.Id));
        Assert.False(second.HasMore);
        Assert.Empty(third.Items);
        Assert.False(third.HasMore);
        Assert.Equal(b, first.Items[0].Account);
        Assert.Equal(a, first.Items[1].Account);
    }

    [Fact]
    public async Task A_unified_inbox_limited_to_one_account_shows_only_that_account()
    {
        (AccountId a, FolderId aInbox) = await AccountAsync("a@example.com");
        (AccountId b, FolderId bInbox) = await AccountAsync("b@example.com");
        await _fixture.DeliverAsync(a, aInbox, "a1", 1);
        StoredMessage b2 = await _fixture.DeliverAsync(b, bInbox, "b2", 2);

        Assert.Equal([b2.Thread], await IdsAsync(new MailboxView(MailboxViewKind.UnifiedInbox, b)));
    }

    [Fact]
    public async Task A_folder_view_shows_only_its_own_folder()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        FolderId work = await _fixture.Mail.CollectionAsync(a, "Work");
        await _fixture.DeliverAsync(a, inbox, "in-inbox", 1);
        StoredMessage w1 = await _fixture.DeliverAsync(a, work, "w1", 2);
        StoredMessage w2 = await _fixture.DeliverAsync(a, work, "w2", 3);

        Assert.Equal([w2.Thread, w1.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Folder, a, work)));
    }

    [Fact]
    public async Task A_folder_view_naming_a_folder_of_another_account_is_empty()
    {
        (AccountId a, _) = await AccountAsync("a@example.com");
        (AccountId b, FolderId bInbox) = await AccountAsync("b@example.com");
        await _fixture.DeliverAsync(b, bInbox, "b1", 1);

        Assert.Empty(await IdsAsync(new MailboxView(MailboxViewKind.Folder, a, bInbox)));
    }

    [Fact]
    public async Task A_label_view_shows_the_threads_carrying_the_label_and_an_inbox_label_joins_the_unified_inbox()
    {
        AccountId gmail = await _fixture.Mail.AddAccountAsync("g@example.com", usesLabels: true);
        FolderId allMail = await _fixture.Mail.CollectionAsync(gmail, "[Gmail]/All Mail", CollectionRole.All);
        FolderId inboxLabel = await _fixture.Mail.CollectionAsync(gmail, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        FolderId work = await _fixture.Mail.CollectionAsync(gmail, "Work", kind: CollectionKind.Label);
        StoredMessage labeled = await _fixture.DeliverAsync(gmail, allMail, "labeled", 1);
        StoredMessage inboxed = await _fixture.DeliverAsync(gmail, allMail, "inboxed", 2);
        await _fixture.DeliverAsync(gmail, allMail, "plain", 3);
        await _fixture.Mail.WriteAsync(t =>
        {
            _fixture.Store.SetLabels(t, labeled.Id, [work]);
            _fixture.Store.SetLabels(t, inboxed.Id, [inboxLabel]);
        });

        Assert.Equal([labeled.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Label, gmail, work)));
        Assert.Equal([inboxed.Thread], await IdsAsync(new MailboxView(MailboxViewKind.UnifiedInbox)));
    }

    [Fact]
    public async Task The_starred_view_uses_each_account_starred_view_collection()
    {
        (AccountId a, FolderId aInbox) = await AccountAsync("a@example.com");
        (AccountId b, FolderId bInbox) = await AccountAsync("b@example.com");
        StoredMessage s1 = await _fixture.DeliverAsync(a, aInbox, "s1", 1, PlacementFlagSet.Seen | PlacementFlagSet.Flagged);
        StoredMessage s2 = await _fixture.DeliverAsync(b, bInbox, "s2", 2, PlacementFlagSet.Seen | PlacementFlagSet.Flagged);
        await _fixture.DeliverAsync(a, aInbox, "plain", 3);

        Assert.Equal([s2.Thread, s1.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Starred)));
        Assert.Equal([s1.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Starred, a)));
    }

    [Fact]
    public async Task The_drafts_view_uses_each_account_drafts_folder()
    {
        (AccountId a, FolderId aInbox) = await AccountAsync("a@example.com");
        (AccountId b, _) = await AccountAsync("b@example.com");
        FolderId aDrafts = await _fixture.Mail.CollectionAsync(a, "Drafts", CollectionRole.Drafts);
        FolderId bDrafts = await _fixture.Mail.CollectionAsync(b, "Drafts", CollectionRole.Drafts);
        StoredMessage d1 = await _fixture.DeliverAsync(a, aDrafts, "d1", 1, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
        StoredMessage d2 = await _fixture.DeliverAsync(b, bDrafts, "d2", 2, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
        await _fixture.DeliverAsync(a, aInbox, "received", 3);

        ThreadListPage page = await _fixture.FreshAsync(new MailboxView(MailboxViewKind.Drafts), 10);

        Assert.Equal([d2.Thread, d1.Thread], page.Items.Select(i => i.Id));
        Assert.All(page.Items, item => Assert.True(item.HasDraft));
    }

    [Fact]
    public async Task The_sent_view_uses_each_account_sent_folder()
    {
        (AccountId a, FolderId aInbox) = await AccountAsync("a@example.com");
        FolderId sent = await _fixture.Mail.CollectionAsync(a, "Sent", CollectionRole.Sent);
        StoredMessage s1 = await _fixture.DeliverAsync(a, sent, "s1", 1, from: "a@example.com");
        await _fixture.DeliverAsync(a, aInbox, "received", 2);

        Assert.Equal([s1.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Sent)));
    }

    [Fact]
    public async Task The_all_mail_view_shows_visible_threads_but_not_those_only_in_trash()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        FolderId archive = await _fixture.Mail.CollectionAsync(a, "Archive", CollectionRole.Archive);
        FolderId trash = await _fixture.Mail.CollectionAsync(a, "Trash", CollectionRole.Trash);
        StoredMessage x = await _fixture.DeliverAsync(a, inbox, "x", 1);
        StoredMessage y = await _fixture.DeliverAsync(a, archive, "y", 2);
        await _fixture.DeliverAsync(a, trash, "z", 3);

        Assert.Equal([y.Thread, x.Thread], await IdsAsync(new MailboxView(MailboxViewKind.AllMail)));
    }

    [Fact]
    public async Task A_view_with_search_text_has_no_results_and_never_changes()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        await _fixture.DeliverAsync(a, inbox, "match", 1);
        var view = new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = "match" };

        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await _fixture.OpenAsync(view);
        using (query)
        {
            await _fixture.DeliverAsync(a, inbox, "match-again", 2);
            _fixture.Settle();

            Assert.Empty(mirror.Items);
            Assert.False(mirror.HasMore);
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task The_unread_filter_and_the_unread_mark_use_the_unread_count_within_the_view()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        FolderId archive = await _fixture.Mail.CollectionAsync(a, "Archive", CollectionRole.Archive);

        // 收件匣中的那封已讀，未讀的回覆只在封存中：討論串有未讀的郵件，但在收件匣中不是未讀
        StoredMessage readHere = await _fixture.DeliverAsync(a, inbox, "read-here", 1);
        await _fixture.DeliverAsync(a, archive, "unread-elsewhere", 2, PlacementFlagSet.None, replyTo: "read-here");
        StoredMessage unread = await _fixture.DeliverAsync(a, inbox, "unread", 3, PlacementFlagSet.None);

        ThreadListPage inboxAll = await _fixture.FreshAsync(new MailboxView(MailboxViewKind.Folder, a, inbox), 10);
        Assert.Equal([unread.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Folder, a, inbox) { Filter = ThreadFilter.Unread }));
        Assert.Equal([readHere.Thread], await IdsAsync(new MailboxView(MailboxViewKind.Folder, a, archive) { Filter = ThreadFilter.Unread }));
        Assert.Equal([true, false], inboxAll.Items.Select(i => i.IsUnread));
    }

    [Fact]
    public async Task The_starred_filter_keeps_threads_with_a_starred_message()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        StoredMessage starred = await _fixture.DeliverAsync(a, inbox, "starred", 1, PlacementFlagSet.Seen | PlacementFlagSet.Flagged);
        await _fixture.DeliverAsync(a, inbox, "plain", 2);

        Assert.Equal([starred.Thread], await IdsAsync(new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.Starred }));
    }

    [Fact]
    public async Task The_attachment_filter_keeps_threads_with_an_attachment()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        StoredMessage attached = await _fixture.DeliverAsync(
            a,
            inbox,
            "attached",
            1,
            parts: [new MessagePart("1", "text/plain", PartRole.Body), new MessagePart("2", "application/pdf", PartRole.Attachment)]);
        await _fixture.DeliverAsync(a, inbox, "plain", 2);

        ThreadListPage page = await _fixture.FreshAsync(new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.HasAttachments }, 10);

        Assert.Equal([attached.Thread], page.Items.Select(i => i.Id));
        Assert.True(page.Items[0].HasAttachments);
    }

    [Fact]
    public async Task The_all_filter_keeps_every_thread_of_the_view()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        StoredMessage plain = await _fixture.DeliverAsync(a, inbox, "plain", 1);
        StoredMessage unread = await _fixture.DeliverAsync(a, inbox, "unread", 2, PlacementFlagSet.None);

        Assert.Equal([unread.Thread, plain.Thread], await IdsAsync(new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.All }));
    }

    [Fact]
    public async Task Last_activity_and_unread_come_from_the_membership_and_the_other_fields_from_the_thread()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("me@example.com");
        FolderId sent = await _fixture.Mail.CollectionAsync(a, "Sent", CollectionRole.Sent);
        StoredMessage original = await _fixture.DeliverAsync(a, inbox, "question", 1, PlacementFlagSet.None, from: "alice@example.com");

        // 回覆只在寄件備份中：收件匣中的最後時間不變
        await _fixture.Mail.WriteAsync(t =>
        {
            StoredMessage reply = _fixture.Store.WriteMessage(t, a, TestMail.Message(
                "<answer@test>",
                subject: "Re: question",
                from: "me@example.com",
                to: ["alice@example.com", "bob@example.com"],
                date: ListFixture.At(3),
                received: ListFixture.At(3),
                inReplyTo: ["<question@test>"]));
            _fixture.Store.UpsertPlacement(t, reply.Id, sent, 1, 1000, PlacementFlagSet.Seen | PlacementFlagSet.Flagged);
            _fixture.Store.SetSnippet(t, reply.Id, "Here is the answer");
        });

        ThreadSummary inInbox = Assert.Single((await _fixture.FreshAsync(new MailboxView(MailboxViewKind.Folder, a, inbox), 10)).Items);
        ThreadSummary inSent = Assert.Single((await _fixture.FreshAsync(new MailboxView(MailboxViewKind.Sent), 10)).Items);

        Assert.Equal(original.Thread, inInbox.Id);
        Assert.Equal(a, inInbox.Account);
        Assert.Equal(ListFixture.At(1), inInbox.LastActivity);
        Assert.True(inInbox.IsUnread);
        Assert.Equal(ListFixture.At(3), inSent.LastActivity);
        Assert.False(inSent.IsUnread);
        foreach (ThreadSummary item in new[] { inInbox, inSent })
        {
            Assert.Equal("question", item.Subject);
            Assert.Equal("Here is the answer", item.Snippet);
            Assert.Equal(2, item.MessageCount);
            Assert.Equal([new EmailAddress(null, "alice@example.com")], item.Senders);
            Assert.Equal([new EmailAddress(null, "alice@example.com"), new EmailAddress(null, "bob@example.com")], item.Recipients);
            Assert.True(item.IsStarred);
            Assert.False(item.HasAttachments);
            Assert.False(item.HasDraft);
            Assert.False(item.IsPendingSync);
            Assert.False(item.NeedsAttention);
        }
    }

    [Fact]
    public async Task Display_names_and_missing_snippets_are_read_as_stored()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("me@example.com");
        await _fixture.Mail.WriteAsync(t =>
        {
            IncomingMessage message = TestMail.Message("<named@test>", subject: "", received: ListFixture.At(1)) with
            {
                Addresses = new MessageAddresses { From = [new EmailAddress("愛麗絲 \"A\"", "alice@example.com")], To = [new EmailAddress(null, "me@example.com")] },
            };
            StoredMessage stored = _fixture.Store.WriteMessage(t, a, message);
            _fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, 1, PlacementFlagSet.Seen);
        });

        ThreadSummary item = Assert.Single((await _fixture.FreshAsync(new MailboxView(MailboxViewKind.UnifiedInbox), 10)).Items);

        Assert.Equal([new EmailAddress("愛麗絲 \"A\"", "alice@example.com")], item.Senders);
        Assert.Empty(item.Recipients);
        Assert.Equal(string.Empty, item.Subject);
        Assert.Null(item.Snippet);
    }

    [Fact]
    public async Task Pages_continue_after_the_last_loaded_item_without_gaps_or_repeats_even_when_times_are_equal()
    {
        (AccountId a, FolderId inbox) = await AccountAsync("a@example.com");
        int[] minutes = [1, 2, 2, 2, 3, 4, 4];
        for (int i = 0; i < minutes.Length; i++)
        {
            await _fixture.DeliverAsync(a, inbox, $"t{i}", minutes[i]);
        }

        var view = new MailboxView(MailboxViewKind.Folder, a, inbox);
        List<ThreadId> all = [.. (await _fixture.FreshAsync(view, 100)).Items.Select(i => i.Id)];
        using IThreadListQuery query = _fixture.Source.Open(view);
        var paged = new List<ThreadId>();
        var hasMore = new List<bool>();
        for (int i = 0; i < 4; i++)
        {
            ThreadListPage page = await query.LoadMoreAsync(2, TestContext.Current.CancellationToken);
            paged.AddRange(page.Items.Select(item => item.Id));
            hasMore.Add(page.HasMore);
        }

        Assert.Equal(7, all.Count);
        Assert.Equal(all, paged);
        Assert.Equal([true, true, true, false], hasMore);
    }

    private async Task<(AccountId Account, FolderId Inbox)> AccountAsync(string address)
    {
        AccountId account = await _fixture.Mail.AddAccountAsync(address);
        FolderId inbox = await _fixture.Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        return (account, inbox);
    }

    private async Task<List<ThreadId>> IdsAsync(MailboxView view) => [.. (await _fixture.FreshAsync(view, 100)).Items.Select(i => i.Id)];
}
