using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>帳號、集合、副本、旗標、成員關係、彙總、計數與變更集的個別規則。</summary>
public sealed class MailStoreTests
{
    [Fact]
    public async Task New_account_gets_both_view_collections_the_next_sort_order_and_publishes_its_structure()
    {
        using var fixture = new MailFixture();

        AccountId first = await fixture.AddAccountAsync("a@example.com");
        AccountId second = await fixture.AddAccountAsync("b@example.com");

        Assert.Equal([0L, 1L], fixture.Query<long>("SELECT sort_order FROM account ORDER BY id"));
        (FolderId starred, FolderId allMail) = fixture.Views(second);
        Assert.Equal(("view", "starred", "starred"), fixture.Query<(string, string, string)>("SELECT kind, path, role FROM folder WHERE id = @id", new { id = starred.Value }).Single());
        Assert.Equal(("view", "all_mail", "all_mail"), fixture.Query<(string, string, string)>("SELECT kind, path, role FROM folder WHERE id = @id", new { id = allMail.Value }).Single());
        Assert.Equal(fixture.Time.Now.ToUnixTimeMilliseconds(), fixture.Scalar<long>("SELECT created_at FROM account WHERE id = @id", new { id = first.Value }));

        ChangeSet set = fixture.LastChanges;
        Assert.Equal([second], set.Accounts);
        Assert.Equal(
            [new FolderChange(starred, second, FolderChangeKind.Structure), new FolderChange(allMail, second, FolderChangeKind.Structure)],
            set.Folders.OrderBy(f => f.Folder.Value));
    }

    [Fact]
    public async Task Identity_color_is_the_smallest_index_among_the_least_used_colors()
    {
        using var fixture = new MailFixture();
        var accounts = new List<AccountId>();
        for (int i = 0; i < 10; i++)
        {
            accounts.Add(await fixture.AddAccountAsync($"a{i}@example.com"));
        }

        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8, 1, 2], fixture.Query<long>("SELECT identity_color FROM account ORDER BY id"));

        // 顏色 3 與 4 的帳號移除後，它們成為使用最少的顏色，編號小的先被使用
        await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, accounts[2]));
        await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, accounts[3]));
        await fixture.AddAccountAsync("c@example.com");
        await fixture.AddAccountAsync("d@example.com");
        await fixture.AddAccountAsync("e@example.com");

        Assert.Equal([3L, 4, 3], fixture.Query<long>("SELECT identity_color FROM account ORDER BY id DESC LIMIT 3").AsEnumerable().Reverse());
    }

    [Fact]
    public async Task Whether_an_account_uses_labels_cannot_change_once_it_has_folders()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.SetUsesLabels(t, account, true)));
        await fixture.WriteAsync(t => fixture.Store.SetUsesLabels(t, account, false));
    }

    [Fact]
    public async Task Deleting_an_account_cascades_through_every_table_and_reports_threads_folders_and_unreferenced_content()
    {
        using var fixture = new MailFixture();
        AccountId keep = await fixture.AddAccountAsync("keep@example.com");
        FolderId keepInbox = await fixture.CollectionAsync(keep, "INBOX", CollectionRole.Inbox);
        StoredMessage kept = await fixture.DeliverAsync(keep, keepInbox, TestMail.Message("<k@x>", parts: [new MessagePart("1", "text/plain", PartRole.Body)]), uid: 1);
        await fixture.WriteAsync(t => fixture.Store.WritePartContent(t, kept.Id, "1", TestMail.Hash(1), 10));

        AccountId gone = await fixture.AddAccountAsync("gone@example.com", usesLabels: true);
        FolderId all = await fixture.CollectionAsync(gone, "[Gmail]/All Mail", CollectionRole.All);
        FolderId label = await fixture.CollectionAsync(gone, "Work", kind: CollectionKind.Label);
        StoredMessage message = await fixture.DeliverAsync(
            gone, all, TestMail.Message("<g@x>", providerMessageId: "1", providerThreadId: "9", references: ["<root@x>"], parts: [new MessagePart("1", "text/plain", PartRole.Body)]), uid: 1);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.SetLabels(t, message.Id, [label]);
            fixture.Store.WritePartContent(t, message.Id, "1", TestMail.Hash(1), 10);
            fixture.Store.WriteRawContent(t, message.Id, TestMail.Hash(2));
        });
        (FolderId starred, FolderId allMail) = fixture.Views(gone);

        IReadOnlyList<string> unreferenced = await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, gone));

        Assert.Equal([TestMail.Hash(2)], unreferenced);
        foreach (string table in new[] { "folder", "thread", "thread_reference", "message" })
        {
            Assert.Equal(0, fixture.Scalar<long>($"SELECT count(*) FROM {table} WHERE account_id = @id", new { id = gone.Value }));
        }

        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM placement"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM message_label"));
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM message_part"));
        Assert.Equal(2, fixture.Scalar<long>("SELECT count(*) FROM thread_folder"));

        ChangeSet set = fixture.LastChanges;
        Assert.Equal([gone], set.Accounts);
        Assert.Equal(
            new[] { all.Value, label.Value, starred.Value, allMail.Value }.Order(),
            set.Folders.Where(f => f.Kind == FolderChangeKind.Structure).Select(f => f.Folder.Value).Order());
        ThreadChange thread = Assert.Single(set.Threads);
        Assert.Equal(message.Thread, thread.Thread);
        Assert.Equal(new HashSet<FolderId> { all, label, allMail }, thread.Before);
        Assert.Empty(thread.After);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Detected_role_that_another_collection_already_has_becomes_general()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);

        FolderId other = await fixture.CollectionAsync(account, "Other", CollectionRole.Inbox);

        Assert.Equal("general", Role(fixture, other));
        Assert.Equal("inbox", Role(fixture, inbox));

        // 原來的集合不再有這個角色之後，下一次偵測就能取得它
        await fixture.CollectionAsync(account, "INBOX", CollectionRole.General);
        await fixture.CollectionAsync(account, "Other", CollectionRole.Inbox);
        Assert.Equal("inbox", Role(fixture, other));
    }

    [Fact]
    public async Task User_assigned_role_is_not_overridden_by_detection_and_takes_the_role_from_its_holder()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        FolderId mine = await fixture.CollectionAsync(account, "My Sent");

        await fixture.WriteAsync(t => fixture.Store.AssignRole(t, mine, CollectionRole.Sent));
        ChangeSet set = fixture.LastChanges;
        await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        await fixture.CollectionAsync(account, "My Sent", CollectionRole.General);

        Assert.Equal("sent", Role(fixture, mine));
        Assert.Equal("user", fixture.Scalar<string>("SELECT role_source FROM folder WHERE id = @id", new { id = mine.Value }));
        Assert.Equal("general", Role(fixture, sent));
        Assert.Equal(
            [new FolderChange(sent, account, FolderChangeKind.Structure), new FolderChange(mine, account, FolderChangeKind.Structure)],
            set.Folders.OrderBy(f => f.Folder.Value));
    }

    [Fact]
    public async Task All_mail_role_belongs_only_to_folders_of_accounts_that_use_labels()
    {
        using var fixture = new MailFixture();
        AccountId imap = await fixture.AddAccountAsync("imap@example.com");
        AccountId gmail = await fixture.AddAccountAsync("gmail@example.com", usesLabels: true);

        FolderId detected = await fixture.CollectionAsync(imap, "All", CollectionRole.All);
        FolderId gmailAll = await fixture.CollectionAsync(gmail, "[Gmail]/All Mail", CollectionRole.All);
        FolderId label = await fixture.CollectionAsync(gmail, "Label", CollectionRole.All, CollectionKind.Label);

        Assert.Equal("general", Role(fixture, detected));
        Assert.Equal("all", Role(fixture, gmailAll));
        Assert.Equal("general", Role(fixture, label));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.AssignRole(t, detected, CollectionRole.All)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.CollectionAsync(imap, "Label", kind: CollectionKind.Label));
    }

    [Fact]
    public async Task View_collections_cannot_be_given_a_role_or_deleted()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        (FolderId starred, _) = fixture.Views(account);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.AssignRole(t, starred, CollectionRole.Inbox)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.DeleteCollection(t, starred)));
    }

    [Fact]
    public async Task Unchanged_collection_upsert_publishes_nothing_and_a_new_delimiter_is_a_structure_change()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId folder = await fixture.CollectionAsync(account, "A");
        int published = fixture.Storage.Published.Count;

        await fixture.CollectionAsync(account, "A");
        Assert.Equal(published, fixture.Storage.Published.Count);

        await fixture.WriteAsync(t => fixture.Store.UpsertCollection(t, account, CollectionKind.Folder, "A", ".", CollectionRole.General));
        Assert.Equal([new FolderChange(folder, account, FolderChangeKind.Structure)], fixture.LastChanges.Folders);
    }

    [Fact]
    public async Task Changing_a_folder_role_recomputes_the_flags_of_its_messages()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId folder = await fixture.CollectionAsync(account, "Bin");
        StoredMessage message = await fixture.DeliverAsync(account, folder, TestMail.Message("<a@x>"), uid: 1);
        (_, FolderId allMail) = fixture.Views(account);
        Assert.Equal((1L, 1L), fixture.Counts(allMail));

        await fixture.WriteAsync(t => fixture.Store.AssignRole(t, folder, CollectionRole.Trash));

        Assert.Equal(0, fixture.Scalar<long>("SELECT is_visible FROM message WHERE id = @id", new { id = message.Id.Value }));
        Assert.Equal((0L, 0L), fixture.Counts(allMail));
        ThreadChange change = Assert.Single(fixture.LastChanges.Threads);
        Assert.Equal(new HashSet<FolderId> { folder, allMail }, change.Before);
        Assert.Equal(new HashSet<FolderId> { folder }, change.After);
        Assert.Contains(fixture.LastChanges.Messages, m => m.Message == message.Id);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Deleting_a_folder_orphans_its_messages_and_reports_that_threads_left_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId other = await fixture.CollectionAsync(account, "Other");
        StoredMessage only = await fixture.DeliverAsync(account, other, TestMail.Message("<a@x>"), uid: 1);
        StoredMessage both = await fixture.DeliverAsync(account, other, TestMail.Message("<b@x>"), uid: 2);
        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, both.Id, inbox, 1, 1, PlacementFlagSet.None));
        (_, FolderId allMail) = fixture.Views(account);

        await fixture.WriteAsync(t => fixture.Store.DeleteCollection(t, other));

        Assert.Equal(fixture.Time.Now.ToUnixTimeMilliseconds(), fixture.Scalar<long?>("SELECT orphaned_at FROM message WHERE id = @id", new { id = only.Id.Value }));
        Assert.Null(fixture.Scalar<long?>("SELECT orphaned_at FROM message WHERE id = @id", new { id = both.Id.Value }));
        Assert.Equal((1L, 1L), fixture.Counts(allMail));
        ChangeSet set = fixture.LastChanges;
        Assert.Equal(new HashSet<FolderId> { other, allMail }, set.Threads.Single(t => t.Thread == only.Thread).Before);
        Assert.Empty(set.Threads.Single(t => t.Thread == only.Thread).After);
        Assert.Equal(new HashSet<FolderId> { inbox, allMail }, set.Threads.Single(t => t.Thread == both.Thread).After);
        Assert.Contains(new FolderChange(other, account, FolderChangeKind.Structure), set.Folders);
        Assert.Contains(new FolderChange(allMail, account, FolderChangeKind.Counts), set.Folders);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Gmail_new_placement_replaces_the_previous_one_and_only_all_mail_junk_and_trash_hold_placements()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId trash = await fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash);
        FolderId other = await fixture.CollectionAsync(account, "[Gmail]/Other");
        FolderId label = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        StoredMessage message = await fixture.DeliverAsync(account, all, TestMail.Message("<a@x>", providerMessageId: "10", providerThreadId: "20"), uid: 5);

        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, trash, 1, 7, PlacementFlagSet.Seen));

        Assert.Equal([(trash.Value, 7L)], fixture.Query<(long, long)>("SELECT folder_id, uid FROM placement"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, other, 1, 1, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, label, 1, 1, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.AssignRole(t, trash, CollectionRole.General)));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Gmail_labels_are_memberships_only_while_the_message_is_in_all_mail()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId trash = await fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        StoredMessage message = await fixture.DeliverAsync(account, all, TestMail.Message("<a@x>", providerMessageId: "1"), uid: 1);
        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [inbox]));
        (_, FolderId allMail) = fixture.Views(account);

        Assert.Equal(new[] { all.Value, inbox.Value, allMail.Value }.Order(), fixture.Memberships(message.Thread).Keys.Order());

        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, trash, 1, 2, PlacementFlagSet.None));

        Assert.Equal([trash.Value], fixture.Memberships(message.Thread).Keys);
        Assert.Equal((0L, 0L), fixture.Counts(inbox));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Labels_must_belong_to_the_account_and_accounts_without_labels_cannot_have_any()
    {
        using var fixture = new MailFixture();
        AccountId gmail = await fixture.AddAccountAsync("g@example.com", usesLabels: true);
        AccountId other = await fixture.AddAccountAsync("o@example.com", usesLabels: true);
        AccountId imap = await fixture.AddAccountAsync("i@example.com");
        FolderId all = await fixture.CollectionAsync(gmail, "[Gmail]/All Mail", CollectionRole.All);
        FolderId foreign = await fixture.CollectionAsync(other, "Work", kind: CollectionKind.Label);
        FolderId imapInbox = await fixture.CollectionAsync(imap, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await fixture.DeliverAsync(gmail, all, TestMail.Message("<a@x>", providerMessageId: "1"), uid: 1);
        StoredMessage imapMessage = await fixture.DeliverAsync(imap, imapInbox, TestMail.Message("<a@x>"), uid: 1);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [foreign])));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [all])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.SetLabels(t, imapMessage.Id, [foreign])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, imapMessage.Id, all, 1, 9, PlacementFlagSet.None)));
        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, imapMessage.Id, []));
    }

    [Fact]
    public async Task Two_copies_with_the_same_identity_in_one_folder_are_one_message_counted_once()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        IncomingMessage toSelf = TestMail.Message("<self@x>", from: "me@example.com", to: ["me@example.com"]);

        StoredMessage first = await fixture.DeliverAsync(account, sent, toSelf, uid: 1);
        StoredMessage second = await fixture.DeliverAsync(account, sent, toSelf with { ReceivedAt = MailFixture.Start.AddMinutes(5) }, uid: 2);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(2, fixture.Scalar<long>("SELECT count(*) FROM placement WHERE message_id = @id", new { id = first.Id.Value }));
        Assert.Equal(1, fixture.Scalar<long>("SELECT message_count FROM thread WHERE id = @id", new { id = first.Thread.Value }));
        Assert.Equal((1L, 1L, MailFixture.Start.ToUnixTimeMilliseconds()), fixture.Memberships(first.Thread)[sent.Value]);
        Assert.Equal((1L, 1L), fixture.Counts(sent));

        // 移除其中一份副本，郵件仍然存在
        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, sent, 1, 1));
        Assert.Null(fixture.Scalar<long?>("SELECT orphaned_at FROM message"));
        Assert.Equal((1L, 1L), fixture.Counts(sent));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Sent_copy_with_bcc_and_the_received_copy_without_it_are_the_same_message()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        IncomingMessage received = TestMail.Message("<m@x>", from: "me@example.com", to: ["bob@example.com"], cc: ["me@example.com"]);
        IncomingMessage sentCopy = received with { Addresses = received.Addresses with { Bcc = [new EmailAddress(null, "hidden@example.com")] } };

        StoredMessage a = await fixture.DeliverAsync(account, sent, sentCopy, uid: 1);
        StoredMessage b = await fixture.DeliverAsync(account, inbox, received, uid: 1);

        Assert.Equal(a.Id, b.Id);
        Assert.False(b.Created);
    }

    [Fact]
    public async Task Message_flags_follow_placements_folder_roles_labels_and_parts()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId drafts = await fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts);
        FolderId junk = await fixture.CollectionAsync(account, "Junk", CollectionRole.Junk);
        FolderId trash = await fixture.CollectionAsync(account, "Trash", CollectionRole.Trash);
        MessagePart[] attachment = [new MessagePart("2", "application/pdf", PartRole.Attachment)];

        StoredMessage unread = await fixture.DeliverAsync(account, inbox, TestMail.Message("<1@x>", parts: attachment), uid: 1, PlacementFlagSet.Flagged);
        StoredMessage draftFlag = await fixture.DeliverAsync(account, inbox, TestMail.Message("<2@x>"), uid: 2, PlacementFlagSet.Draft);
        StoredMessage draftFolder = await fixture.DeliverAsync(account, drafts, TestMail.Message("<3@x>"), uid: 1);
        StoredMessage hidden = await fixture.DeliverAsync(account, junk, TestMail.Message("<4@x>"), uid: 1, PlacementFlagSet.Draft | PlacementFlagSet.Flagged);
        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, hidden.Id, trash, 1, 1, PlacementFlagSet.Seen));

        Assert.Equal((1, 1, 1, 0, 1), Flags(fixture, unread));
        Assert.Equal((1, 0, 0, 1, 0), Flags(fixture, draftFlag));
        Assert.Equal((1, 0, 0, 1, 0), Flags(fixture, draftFolder));

        // 只在垃圾郵件與垃圾桶：不可見所以不是草稿，有一份沒有已讀旗標所以未讀，星號不看可見
        Assert.Equal((0, 1, 1, 0, 0), Flags(fixture, hidden));
        (FolderId starred, FolderId allMail) = fixture.Views(account);
        Assert.False(fixture.Memberships(hidden.Thread).ContainsKey(allMail.Value));
        Assert.False(fixture.Memberships(hidden.Thread).ContainsKey(starred.Value));
        Assert.True(fixture.Memberships(unread.Thread).ContainsKey(starred.Value));

        // 一份副本有已讀旗標不足以讓郵件成為已讀
        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, unread.Id, junk, 1, 2, PlacementFlagSet.Seen));
        Assert.Equal(1, Flags(fixture, unread).Unread);
        await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, inbox, 1, 1, PlacementFlagSet.Seen));
        Assert.Equal((1, 0, 0, 0, 1), Flags(fixture, unread));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Draft_label_makes_a_gmail_message_a_draft()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId drafts = await fixture.CollectionAsync(account, "[Gmail]/Drafts", CollectionRole.Drafts, CollectionKind.Label);
        StoredMessage message = await fixture.DeliverAsync(account, all, TestMail.Message("<d@x>", providerMessageId: "1"), uid: 1);
        Assert.Equal((1, 1, 0, 0, 0), Flags(fixture, message));

        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [drafts]));

        Assert.Equal((1, 0, 0, 1, 0), Flags(fixture, message));
        Assert.Equal((1L, 0L), fixture.Counts(drafts));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Thread_summary_follows_its_existing_messages()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync("Me@Example.com");
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        FolderId drafts = await fixture.CollectionAsync(account, "Drafts", CollectionRole.Drafts);
        DateTimeOffset t0 = MailFixture.Start;

        StoredMessage first = await fixture.DeliverAsync(account, inbox, TestMail.Message("<1@x>", subject: "Plan", from: "alice@example.com", received: t0.AddMinutes(1)), uid: 1);
        await fixture.DeliverAsync(
            account, sent, TestMail.Message("<2@x>", subject: "Re: Plan", from: "me@example.com", to: ["alice@example.com", "Bob@example.com"], cc: ["ME@example.com", "carol@example.com"], received: t0.AddMinutes(2), inReplyTo: ["<1@x>"]), uid: 1, PlacementFlagSet.Seen);
        await fixture.DeliverAsync(
            account, inbox, TestMail.Message("<3@x>", subject: "Re: Plan", from: "BOB@example.com", received: t0.AddMinutes(3), inReplyTo: ["<2@x>"]), uid: 2, PlacementFlagSet.Flagged);
        await fixture.DeliverAsync(
            account, drafts, TestMail.Message("<4@x>", subject: "Draft", from: "dave@example.com", received: t0.AddMinutes(4), inReplyTo: ["<3@x>"]), uid: 1);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.SetSnippet(t, first.Id, "first");
            fixture.Store.SetSnippet(t, new MessageId(fixture.Scalar<long>("SELECT id FROM message WHERE header_message_id = '3@x'")), "third");
            fixture.Store.SetSnippet(t, new MessageId(fixture.Scalar<long>("SELECT id FROM message WHERE header_message_id = '4@x'")), "draft");
        });

        (string Subject, string? Snippet, string Senders, string Recipients, long Count, long Unread, long Starred, long Drafts) thread =
            fixture.Query<(string, string?, string, string, long, long, long, long)>(
                "SELECT subject, snippet, senders, recipients, message_count, unread_count, starred_count, draft_count FROM thread WHERE id = @id",
                new { id = first.Thread.Value }).Single();
        Assert.Equal("Plan", thread.Subject);
        Assert.Equal("third", thread.Snippet);
        Assert.Equal("""[{"name":null,"address":"alice@example.com"},{"name":null,"address":"BOB@example.com"}]""", thread.Senders);
        Assert.Equal("""[{"name":null,"address":"alice@example.com"},{"name":null,"address":"Bob@example.com"},{"name":null,"address":"carol@example.com"}]""", thread.Recipients);
        Assert.Equal((4L, 2L, 1L, 1L), (thread.Count, thread.Unread, thread.Starred, thread.Drafts));

        // 回覆只在寄件備份與草稿中：收件匣的最後時間仍是收件匣中最後一封非草稿郵件
        Dictionary<long, (long Count, long Unread, long Last)> memberships = fixture.Memberships(first.Thread);
        Assert.Equal((2L, 2L, t0.AddMinutes(3).ToUnixTimeMilliseconds()), memberships[inbox.Value]);
        Assert.Equal((1L, 0L, t0.AddMinutes(4).ToUnixTimeMilliseconds()), memberships[drafts.Value]);
        (_, FolderId allMail) = fixture.Views(account);
        Assert.Equal(t0.AddMinutes(3).ToUnixTimeMilliseconds(), memberships[allMail.Value].Last);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Orphans_leave_every_list_until_a_placement_returns_and_are_purged_only_after_the_minimum_age()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", references: ["<root@x>"]), uid: 1);

        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, inbox, 1, 1));
        long orphanedAt = fixture.Time.Now.ToUnixTimeMilliseconds();
        Assert.Equal(orphanedAt, fixture.Scalar<long?>("SELECT orphaned_at FROM message"));
        Assert.Empty(fixture.Memberships(message.Thread));
        Assert.Equal(0, fixture.Scalar<long>("SELECT message_count FROM thread"));

        // 搬移後在目的地被看到：再次出現副本，孤兒時間清除
        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, archive, 1, 1, PlacementFlagSet.None));
        Assert.Null(fixture.Scalar<long?>("SELECT orphaned_at FROM message"));
        Assert.Equal((1L, 1L), fixture.Counts(archive));

        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, archive, 1, 1));
        fixture.Time.Advance(TimeSpan.FromHours(24));
        ContentRelease early = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromHours(24), 10));
        Assert.Equal(0, early.MessageCount);

        fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
        ContentRelease purged = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromHours(24), 10), ChangeOrigin.Maintenance);

        Assert.Equal(1, purged.MessageCount);
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM thread"));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM thread_reference"));
        ChangeSet set = fixture.LastChanges;
        Assert.Equal(ChangeOrigin.Maintenance, set.Origin);
        Assert.Equal(message.Thread, Assert.Single(set.Threads).Thread);
        Assert.Equal(message.Id, Assert.Single(set.Messages).Message);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Purge_respects_the_batch_limit_and_keeps_threads_that_still_have_messages()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage root = await fixture.DeliverAsync(account, inbox, TestMail.Message("<root@x>"), uid: 1);
        for (int i = 0; i < 3; i++)
        {
            StoredMessage reply = await fixture.DeliverAsync(account, inbox, TestMail.Message($"<r{i}@x>", inReplyTo: ["<root@x>"]), uid: 10 + i);
            Assert.Equal(root.Thread, reply.Thread);
        }

        await fixture.WriteAsync(t => fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 2));
        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, root.Id, inbox, 2, 1, PlacementFlagSet.None));
        fixture.Time.Advance(TimeSpan.FromDays(2));

        ContentRelease first = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromDays(1), 2));
        ContentRelease second = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromDays(1), 2));

        Assert.Equal((2, 1), (first.MessageCount, second.MessageCount));
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM message"));
        Assert.Equal(1, fixture.Scalar<long>("SELECT message_count FROM thread"));
        Assert.Empty(fixture.LastChanges.Threads);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now, 0)));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Purge_clears_only_orphans_of_the_given_account_that_were_orphaned_before_the_cutoff()
    {
        using var fixture = new MailFixture();
        AccountId first = await fixture.AddAccountAsync("first@example.com");
        AccountId second = await fixture.AddAccountAsync("second@example.com");
        FolderId firstInbox = await fixture.CollectionAsync(first, "INBOX", CollectionRole.Inbox);
        FolderId secondInbox = await fixture.CollectionAsync(second, "INBOX", CollectionRole.Inbox);
        StoredMessage old = await fixture.DeliverAsync(first, firstInbox, TestMail.Message("<old@x>"), uid: 1);
        StoredMessage otherAccount = await fixture.DeliverAsync(second, secondInbox, TestMail.Message("<other@x>"), uid: 1);
        await fixture.WriteAsync(t =>
        {
            fixture.Store.RemovePlacement(t, firstInbox, 1, 1);
            fixture.Store.RemovePlacement(t, secondInbox, 1, 1);
        });
        DateTimeOffset cutoff = fixture.Time.Now.AddMilliseconds(1);
        fixture.Time.Advance(TimeSpan.FromHours(1));
        StoredMessage recent = await fixture.DeliverAsync(first, firstInbox, TestMail.Message("<recent@x>"), uid: 2);
        await fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, firstInbox, 1, 2));

        ContentRelease purged = await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, first, cutoff, 10), ChangeOrigin.Maintenance);

        // 另一個帳號的孤兒與界線之後才成為孤兒的郵件都保留
        Assert.Equal(1, purged.MessageCount);
        Assert.Equal(new[] { otherAccount.Id.Value, recent.Id.Value }.Order(), fixture.Query<long>("SELECT id FROM message ORDER BY id"));
        Assert.DoesNotContain(old.Id.Value, fixture.Query<long>("SELECT id FROM message"));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Moving_a_thread_between_folders_reports_the_collections_before_and_after()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);
        (_, FolderId allMail) = fixture.Views(account);
        ThreadChange arrival = Assert.Single(fixture.LastChanges.Threads);
        Assert.Empty(arrival.Before);
        Assert.Equal(new HashSet<FolderId> { inbox, allMail }, arrival.After);

        await fixture.WriteAsync(
            t =>
            {
                fixture.Store.UpsertPlacement(t, message.Id, archive, 1, 1, PlacementFlagSet.Seen);
                fixture.Store.RemovePlacement(t, inbox, 1, 1);
            },
            ChangeOrigin.LocalAction);

        ChangeSet set = fixture.LastChanges;
        Assert.Equal(ChangeOrigin.LocalAction, set.Origin);
        ThreadChange move = Assert.Single(set.Threads);
        Assert.Equal(new HashSet<FolderId> { inbox, allMail }, move.Before);
        Assert.Equal(new HashSet<FolderId> { archive, allMail }, move.After);
        Assert.Equal(
            new[] { new FolderChange(inbox, account, FolderChangeKind.Counts), new FolderChange(archive, account, FolderChangeKind.Counts), new FolderChange(allMail, account, FolderChangeKind.Counts) }
                .OrderBy(f => f.Folder.Value),
            set.Folders.OrderBy(f => f.Folder.Value));
        Assert.Equal([new MessageChange(message.Id, message.Thread, account)], set.Messages);
        Assert.Empty(set.Accounts);
    }

    [Fact]
    public async Task Flag_change_that_does_not_change_the_message_publishes_only_the_message()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1, PlacementFlagSet.Seen);

        await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, inbox, 1, 1, PlacementFlagSet.Seen | PlacementFlagSet.Answered));

        ChangeSet set = fixture.LastChanges;
        Assert.Equal([new MessageChange(message.Id, message.Thread, account)], set.Messages);
        Assert.Empty(set.Threads);
        Assert.Empty(set.Folders);

        int published = fixture.Storage.Published.Count;
        Assert.True(await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, inbox, 1, 1, PlacementFlagSet.Seen | PlacementFlagSet.Answered)));
        Assert.False(await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, inbox, 1, 99, PlacementFlagSet.Seen)));
        Assert.Equal(published, fixture.Storage.Published.Count);
    }

    [Fact]
    public async Task Reading_a_message_changes_unread_counts_and_reports_the_thread_without_moving_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);
        (_, FolderId allMail) = fixture.Views(account);
        Assert.Equal((1L, 1L), fixture.Counts(inbox));

        await fixture.WriteAsync(t => fixture.Store.SetPlacementFlags(t, inbox, 1, 1, PlacementFlagSet.Seen), ChangeOrigin.LocalAction);

        Assert.Equal((1L, 0L), fixture.Counts(inbox));
        ThreadChange change = Assert.Single(fixture.LastChanges.Threads);
        Assert.Equal(change.Before, change.After);
        Assert.Contains(new FolderChange(inbox, account, FolderChangeKind.Counts), fixture.LastChanges.Folders);
        Assert.Contains(new FolderChange(allMail, account, FolderChangeKind.Counts), fixture.LastChanges.Folders);
        Assert.Equal(message.Id, Assert.Single(fixture.LastChanges.Messages).Message);
    }

    [Fact]
    public async Task New_epoch_removes_every_placement_of_the_old_one()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage a = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1, uidValidity: 7);
        StoredMessage b = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>"), uid: 2, uidValidity: 7);
        await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1, uidValidity: 8);

        int removed = await fixture.WriteAsync(t => fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 8));

        Assert.Equal(2, removed);
        Assert.Equal([(a.Id.Value, 8L)], fixture.Query<(long, long)>("SELECT message_id, uid_validity FROM placement"));
        Assert.NotNull(fixture.Scalar<long?>("SELECT orphaned_at FROM message WHERE id = @id", new { id = b.Id.Value }));
        Assert.Equal((1L, 1L), fixture.Counts(inbox));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_placement_slot_reused_for_another_message_moves_to_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage a = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);

        StoredMessage b = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>"), uid: 1);

        Assert.Equal([b.Id.Value], fixture.Query<long>("SELECT message_id FROM placement"));
        Assert.NotNull(fixture.Scalar<long?>("SELECT orphaned_at FROM message WHERE id = @id", new { id = a.Id.Value }));
        Assert.Contains(fixture.LastChanges.Messages, m => m.Message == a.Id);
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Placement_must_be_in_a_folder_of_the_same_account()
    {
        using var fixture = new MailFixture();
        AccountId a = await fixture.AddAccountAsync("a@example.com");
        AccountId b = await fixture.AddAccountAsync("b@example.com");
        FolderId inboxA = await fixture.CollectionAsync(a, "INBOX", CollectionRole.Inbox);
        FolderId inboxB = await fixture.CollectionAsync(b, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await fixture.DeliverAsync(a, inboxA, TestMail.Message("<a@x>"), uid: 1);
        (FolderId starred, _) = fixture.Views(a);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, inboxB, 1, 2, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, starred, 1, 2, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, inboxA, 0, 2, PlacementFlagSet.None)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, inboxA, 1, 2, (PlacementFlagSet)64)));
    }

    [Fact]
    public async Task Each_remaining_operation_records_its_change()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: false);
        await fixture.WriteAsync(t => fixture.Store.SetUsesLabels(t, account, true));
        Assert.Equal([account], fixture.LastChanges.Accounts);

        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        Assert.Equal([new FolderChange(all, account, FolderChangeKind.Structure)], fixture.LastChanges.Folders);
        FolderId work = await fixture.CollectionAsync(account, "Work", kind: CollectionKind.Label);
        (_, FolderId allMail) = fixture.Views(account);

        // 還沒有副本的郵件只記錄郵件本身；討論串沒有屬於任何集合，也沒有可見的改變
        StoredMessage message = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", providerMessageId: "1")));
        Assert.Equal([new MessageChange(message.Id, message.Thread, account)], fixture.LastChanges.Messages);
        Assert.Empty(fixture.LastChanges.Threads);

        await fixture.WriteAsync(t => fixture.Store.UpsertPlacement(t, message.Id, all, 1, 1, PlacementFlagSet.Seen));
        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [work]));
        ThreadChange labelled = Assert.Single(fixture.LastChanges.Threads);
        Assert.Equal(new HashSet<FolderId> { all, allMail }, labelled.Before);
        Assert.Equal(new HashSet<FolderId> { all, allMail, work }, labelled.After);
        Assert.Equal([new FolderChange(work, account, FolderChangeKind.Counts)], fixture.LastChanges.Folders);
        Assert.Equal([new MessageChange(message.Id, message.Thread, account)], fixture.LastChanges.Messages);

        await fixture.WriteAsync(t => fixture.Store.SetSnippet(t, message.Id, "hello"));
        ThreadChange snippet = Assert.Single(fixture.LastChanges.Threads);
        Assert.Equal(snippet.Before, snippet.After);
        Assert.Empty(fixture.LastChanges.Folders);
        Assert.Equal("hello", fixture.Scalar<string>("SELECT snippet FROM thread"));

        int published = fixture.Storage.Published.Count;
        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, message.Id, [work]));
        await fixture.WriteAsync(t => fixture.Store.SetSnippet(t, message.Id, "hello"));
        Assert.Equal(published, fixture.Storage.Published.Count);
    }

    [Fact]
    public void Reopening_the_same_connection_object_does_not_reuse_statements_prepared_on_the_old_handle()
    {
        var store = new MailStore(new ManualTime(MailFixture.Start));
        using var database = new FileMailDatabase(store);
        (AccountId account, FolderId inbox) = database.Execute(t =>
        {
            AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
        });
        database.Execute(t => store.UpsertPlacement(t, store.WriteMessage(t, account, TestMail.Message("<a@x>")).Id, inbox, 1, 1, PlacementFlagSet.None));

        database.Reopen();
        database.Execute(t => store.UpsertPlacement(t, store.WriteMessage(t, account, TestMail.Message("<b@x>")).Id, inbox, 1, 2, PlacementFlagSet.None));

        Assert.Empty(MailOracle.Verify(database.Connection));
        Assert.Equal(2, MailOracle.Database.Load(database.Connection).Messages.Count);
    }

    private static string Role(MailFixture fixture, FolderId folder) =>
        fixture.Scalar<string>("SELECT role FROM folder WHERE id = @id", new { id = folder.Value });

    private static (long Visible, long Unread, long Starred, long Draft, long Attachments) Flags(MailFixture fixture, StoredMessage message) =>
        fixture.Query<(long, long, long, long, long)>(
            "SELECT is_visible, is_unread, is_starred, is_draft, has_attachments FROM message WHERE id = @id", new { id = message.Id.Value }).Single();
}
