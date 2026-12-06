using System.Threading.Channels;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Snooze;

/// <summary>
/// 稍後處理在清單與計數上的效果：收件匣與統一收件匣的清單、未讀篩選、未讀數與討論串數排除稍後處理中的討論串，
/// 「稍後處理」檢視依喚回時間列出它們並與它的數量一致；喚回的討論串排在喚回時刻的位置直到開啟；
/// 所有郵件與搜尋結果仍找得到並標示喚回時間；從收件匣稍後處理時清單以本機操作移除它。
/// </summary>
public sealed class SnoozeListTests : IDisposable
{
    private static readonly MailboxView UnifiedInbox = new(MailboxViewKind.UnifiedInbox);
    private static readonly MailboxView Snoozed = new(MailboxViewKind.Snoozed);

    private readonly SnoozeFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_inbox_lists_and_counts_leave_out_snoozed_conversations_and_the_snoozed_view_lists_them()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage unreadSnoozed = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        StoredMessage readSnoozed = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1, PlacementFlagSet.Seen);
        StoredMessage unread = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 2);
        StoredMessage read = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 3, PlacementFlagSet.Seen);

        await _fixture.Service.SnoozeAsync([unreadSnoozed.Thread], SnoozeFixture.Start.AddDays(2), Token);
        await _fixture.Service.SnoozeAsync([readSnoozed.Thread], SnoozeFixture.Start.AddDays(1), Token);

        var inbox = new MailboxView(MailboxViewKind.Folder, mailbox.Account, mailbox.Inbox);
        Assert.Equal([read.Thread, unread.Thread], (await _fixture.ListAsync(UnifiedInbox)).Select(t => t.Id));
        Assert.Equal([read.Thread, unread.Thread], (await _fixture.ListAsync(inbox)).Select(t => t.Id));
        Assert.Equal([unread.Thread], (await _fixture.ListAsync(UnifiedInbox with { Filter = ThreadFilter.Unread })).Select(t => t.Id));

        MailboxDirectory directory = await _fixture.DirectoryAsync();
        Assert.Equal(new FolderCounts(Unread: 1, Total: 2), directory.CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
        Assert.Equal(new FolderCounts(Unread: 1, Total: 2), SnoozeFixture.InboxCounts(directory, mailbox));
        Assert.Equal(new FolderCounts(Unread: 1, Total: 2), directory.CrossAccountCounts[MailboxViewKind.Snoozed]);

        IReadOnlyList<ThreadSummary> snoozed = await _fixture.ListAsync(Snoozed);
        Assert.Equal([readSnoozed.Thread, unreadSnoozed.Thread], snoozed.Select(t => t.Id));
        Assert.Equal([SnoozeFixture.Start.AddDays(1), SnoozeFixture.Start.AddDays(2)], snoozed.Select(t => t.LastActivity));
        Assert.Equal([SnoozeFixture.Start.AddDays(1), SnoozeFixture.Start.AddDays(2)], snoozed.Select(t => t.SnoozedUntil));
        Assert.Equal([false, true], snoozed.Select(t => t.IsUnread));
        Assert.Equal([unreadSnoozed.Thread], (await _fixture.ListAsync(Snoozed with { Filter = ThreadFilter.Unread })).Select(t => t.Id));
        Assert.Equal([unreadSnoozed.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Snoozed, mailbox.Account) { Filter = ThreadFilter.Unread })).Select(t => t.Id));
    }

    [Fact]
    public async Task The_snoozed_view_pages_in_wake_up_order()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        var expected = new List<ThreadId>();
        for (int i = 0; i < 5; i++)
        {
            StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: i);
            await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(10 - i), Token);
            expected.Insert(0, message.Thread);
        }

        using IThreadListQuery query = _fixture.Lists.Open(Snoozed);
        ThreadListPage first = await query.LoadMoreAsync(2, Token);
        ThreadListPage second = await query.LoadMoreAsync(2, Token);
        ThreadListPage third = await query.LoadMoreAsync(2, Token);

        Assert.Equal(expected, first.Items.Concat(second.Items).Concat(third.Items).Select(t => t.Id));
        Assert.Equal([true, true, false], new[] { first.HasMore, second.HasMore, third.HasMore });
    }

    [Fact]
    public async Task A_woken_conversation_sits_at_its_wake_up_time_in_the_inbox_until_it_is_opened()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage oldest = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, PlacementFlagSet.Seen);
        StoredMessage middle = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 10, PlacementFlagSet.Seen);
        StoredMessage newest = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 20, PlacementFlagSet.Seen);
        await _fixture.Service.SnoozeAsync([oldest.Thread], SnoozeFixture.Start.AddHours(1), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        IReadOnlyList<ThreadSummary> woken = await _fixture.ListAsync(UnifiedInbox);
        Assert.Equal([oldest.Thread, newest.Thread, middle.Thread], woken.Select(t => t.Id));
        Assert.Equal(SnoozeFixture.Start.AddHours(1), woken[0].LastActivity);
        Assert.True(woken[0].IsUnread);
        Assert.Null(woken[0].SnoozedUntil);
        Assert.Equal([oldest.Thread], (await _fixture.ListAsync(UnifiedInbox with { Filter = ThreadFilter.Unread })).Select(t => t.Id));
        Assert.Equal(new FolderCounts(Unread: 1, Total: 3), (await _fixture.DirectoryAsync()).CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
        Assert.Empty(await _fixture.ListAsync(Snoozed));

        // 已喚回的討論串在界線上：分頁的每一頁都不重複、不遺漏
        using (IThreadListQuery query = _fixture.Lists.Open(UnifiedInbox))
        {
            ThreadListPage first = await query.LoadMoreAsync(1, Token);
            ThreadListPage rest = await query.LoadMoreAsync(5, Token);
            Assert.Equal([oldest.Thread, newest.Thread, middle.Thread], first.Items.Concat(rest.Items).Select(t => t.Id));
        }

        await _fixture.Service.ClearWakeOrderAsync(oldest.Thread, Token);

        IReadOnlyList<ThreadSummary> opened = await _fixture.ListAsync(UnifiedInbox);
        Assert.Equal([newest.Thread, middle.Thread, oldest.Thread], opened.Select(t => t.Id));
        Assert.Equal(SnoozeFixture.Start, opened[2].LastActivity);
    }

    [Fact]
    public async Task A_woken_conversation_that_is_no_longer_in_the_inbox_stays_where_it_is()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage archived = await _fixture.DeliverAsync(mailbox, mailbox.Archive, minute: 0, PlacementFlagSet.Seen);
        await _fixture.Service.SnoozeAsync([archived.Thread], SnoozeFixture.Start.AddHours(1), Token);
        Assert.Equal([archived.Thread], (await _fixture.ListAsync(Snoozed)).Select(t => t.Id));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Empty(await _fixture.ListAsync(UnifiedInbox));
        IReadOnlyList<ThreadSummary> archive = await _fixture.ListAsync(new MailboxView(MailboxViewKind.Folder, mailbox.Account, mailbox.Archive));
        Assert.Equal([archived.Thread], archive.Select(t => t.Id));
        Assert.Equal(SnoozeFixture.Start, archive[0].LastActivity);
        Assert.True(archive[0].IsUnread);
    }

    [Fact]
    public async Task All_mail_and_search_results_still_find_a_snoozed_conversation_and_mark_it()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage snoozed = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, subject: "quarterly budget");
        StoredMessage other = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1, subject: "quarterly review");
        await _fixture.Service.SnoozeAsync([snoozed.Thread], SnoozeFixture.Start.AddDays(1), Token);

        IReadOnlyList<ThreadSummary> all = await _fixture.ListAsync(new MailboxView(MailboxViewKind.AllMail));
        Assert.Equal([other.Thread, snoozed.Thread], all.Select(t => t.Id));
        Assert.Equal([null, SnoozeFixture.Start.AddDays(1)], all.Select(t => t.SnoozedUntil));

        foreach (MailboxView scope in new[] { new MailboxView(MailboxViewKind.AllMail), UnifiedInbox })
        {
            IReadOnlyList<ThreadSummary> found = await _fixture.ListAsync(scope with { SearchText = "quarterly" });
            Assert.Equal([other.Thread, snoozed.Thread], found.Select(t => t.Id));
            Assert.Equal(SnoozeFixture.Start.AddDays(1), found.Single(t => t.Id == snoozed.Thread).SnoozedUntil);
        }

        IReadOnlyList<ThreadSummary> fromSnoozed = await _fixture.ListAsync(Snoozed with { SearchText = "budget" });
        Assert.Equal([snoozed.Thread], fromSnoozed.Select(t => t.Id));
    }

    [Fact]
    public async Task A_snoozed_conversation_moved_to_the_trash_leaves_the_snoozed_view_and_its_count()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Trash, minute: 0);

        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddDays(1), Token);

        Assert.Empty(await _fixture.ListAsync(Snoozed));
        Assert.Equal(default, (await _fixture.DirectoryAsync()).CrossAccountCounts[MailboxViewKind.Snoozed]);
    }

    [Fact]
    public async Task Snoozing_from_the_inbox_removes_the_conversation_as_a_local_action_and_waking_brings_it_back()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage first = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        StoredMessage second = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1);
        using IThreadListQuery query = _fixture.Lists.Open(UnifiedInbox);
        await query.LoadMoreAsync(10, Token);
        Channel<ThreadListChange> changes = Channel.CreateUnbounded<ThreadListChange>();
        query.Changed += (_, change) => changes.Writer.TryWrite(change);
        var directoryChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Directory.Changed += (_, _) => directoryChanged.TrySetResult();

        await _fixture.Service.SnoozeAsync([second.Thread], SnoozeFixture.Start.AddHours(1), Token);
        _fixture.Clock.Advance(TimeSpan.FromMilliseconds(200));
        ThreadListChange removed = await changes.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);
        await directoryChanged.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Equal([new ThreadRemoval(second.Thread, RemovalReason.LocalAction)], removed.Removed);
        Assert.Equal([first.Thread], removed.Order);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));
        _fixture.Clock.Advance(TimeSpan.FromMilliseconds(200));
        ThreadListChange back = await changes.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Equal([second.Thread], back.Added.Select(t => t.Id));
        Assert.Equal([second.Thread, first.Thread], back.Order);
    }

    [Fact]
    public async Task In_an_account_that_uses_labels_the_inbox_label_leaves_out_snoozed_conversations_and_orders_woken_ones()
    {
        await _fixture.StartAsync();
        (AccountId account, FolderId inbox, FolderId all) = await _fixture.WriteAsync(t =>
        {
            AccountId id = _fixture.Store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Gmail));
            _fixture.Store.SetUsesLabels(t, id, true);
            FolderId allMail = _fixture.Store.UpsertCollection(t, id, CollectionKind.Folder, "[Gmail]/All Mail", "/", CollectionRole.All);
            FolderId label = _fixture.Store.UpsertCollection(t, id, CollectionKind.Label, "INBOX", "/", CollectionRole.Inbox);
            return (id, label, allMail);
        });
        var mailbox = new SnoozeMailbox(account, inbox, all, all, all);
        StoredMessage older = await _fixture.DeliverAsync(mailbox, all, minute: 0, PlacementFlagSet.Seen);
        StoredMessage newer = await _fixture.DeliverAsync(mailbox, all, minute: 1, PlacementFlagSet.Seen);
        await _fixture.WriteAsync(t =>
        {
            _fixture.Store.SetLabels(t, older.Id, [inbox]);
            _fixture.Store.SetLabels(t, newer.Id, [inbox]);
            return true;
        });

        await _fixture.Service.SnoozeAsync([older.Thread, newer.Thread], SnoozeFixture.Start.AddHours(1), Token);
        Assert.Empty(await _fixture.ListAsync(new MailboxView(MailboxViewKind.Label, account, inbox)));
        Assert.Equal(default, (await _fixture.DirectoryAsync()).CrossAccountCounts[MailboxViewKind.UnifiedInbox]);

        await _fixture.Service.UnsnoozeAsync([newer.Thread], Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Equal([older.Thread, newer.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Label, account, inbox))).Select(t => t.Id));
        Assert.Equal(new FolderCounts(Unread: 1, Total: 2), (await _fixture.DirectoryAsync()).CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
    }
}
