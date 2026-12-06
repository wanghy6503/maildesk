using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>
/// 「提醒」檢視、收件匣的排序與資料夾窗格的計數：檢視依期限排列（已觸發的在最上方），清單項目的時間是期限；
/// 已觸發的討論串在收件匣中排在觸發時刻，直到開啟或已看過；計數與檢視一致。
/// </summary>
public sealed class ReminderListTests : IAsyncDisposable
{
    private readonly ReminderFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task The_reminders_view_lists_fired_reminders_first_then_pending_ones_by_due_time_and_the_count_matches()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage later = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage sooner = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage firing = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage without = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(later.Thread, ReminderFixture.Start.AddDays(3), Token);
        await _fixture.Service.SetAsync(sooner.Thread, ReminderFixture.Start.AddDays(2), Token);
        await _fixture.Service.SetAsync(firing.Thread, ReminderFixture.Start.AddDays(1), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromDays(1));

        IReadOnlyList<ThreadSummary> items = await _fixture.ListAsync(new MailboxView(MailboxViewKind.Reminders));

        Assert.Equal([firing.Thread, sooner.Thread, later.Thread], items.Select(i => i.Id));
        Assert.Equal(
            [ReminderFixture.Start.AddDays(1), ReminderFixture.Start.AddDays(2), ReminderFixture.Start.AddDays(3)],
            items.Select(i => i.LastActivity));
        Assert.DoesNotContain(without.Thread, items.Select(i => i.Id));
        MailboxDirectory directory = await _fixture.DirectoryAsync();
        Assert.Equal(3, directory.CrossAccountCounts[MailboxViewKind.Reminders].Total);
        Assert.Equal(items.Count, (await _fixture.Service.ListActiveAsync(Token)).Count);

        // 一個帳號範圍的檢視與跨帳號的相同；取消之後檢視與計數一起減少
        Assert.Equal(items.Select(i => i.Id), (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Reminders, mailbox.Account))).Select(i => i.Id));
        await _fixture.Service.CancelAsync([sooner.Thread], Token);
        Assert.Equal([firing.Thread, later.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Reminders))).Select(i => i.Id));
        Assert.Equal(2, (await _fixture.DirectoryAsync()).CrossAccountCounts[MailboxViewKind.Reminders].Total);
    }

    [Fact]
    public async Task A_fired_reminder_orders_its_conversation_in_the_inbox_by_the_firing_time_until_it_is_opened()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage newer = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 60);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);
        var inbox = new MailboxView(MailboxViewKind.UnifiedInbox);
        Assert.Equal([newer.Thread, mine.Thread], (await _fixture.ListAsync(inbox)).Select(i => i.Id));

        await _fixture.AdvanceAsync(TimeSpan.FromDays(1));

        IReadOnlyList<ThreadSummary> fired = await _fixture.ListAsync(inbox);
        Assert.Equal([mine.Thread, newer.Thread], fired.Select(i => i.Id));
        Assert.Equal(ReminderFixture.Start.AddDays(1), fired[0].LastActivity);
        Assert.Equal(2, InboxThreads(await _fixture.DirectoryAsync(), mailbox));

        await _fixture.Service.ClearOrderAsync(mine.Thread, Token);

        Assert.Equal([newer.Thread, mine.Thread], (await _fixture.ListAsync(inbox)).Select(i => i.Id));
        ThreadReminder reminder = (await _fixture.Service.GetAsync(mine.Thread, Token))!;
        Assert.True(reminder.NeedsAttention);
        Assert.Null(reminder.OrderedAt);
    }

    [Fact]
    public async Task Marking_a_fired_reminder_seen_also_ends_the_inbox_order_and_a_reply_ends_both()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage seen = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage replied = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage newer = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 60);
        await _fixture.Service.SetAsync(seen.Thread, ReminderFixture.Start.AddHours(2), Token);
        await _fixture.Service.SetAsync(replied.Thread, ReminderFixture.Start.AddHours(2), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(2));
        var inbox = new MailboxView(MailboxViewKind.Folder, mailbox.Account, mailbox.Inbox);
        Assert.Equal([replied.Thread, seen.Thread, newer.Thread], (await _fixture.ListAsync(inbox)).Select(i => i.Id));

        await _fixture.Service.MarkSeenAsync([seen.Thread], Token);
        await _fixture.ArriveReplyAsync(mailbox, replied, "alice@example.com");
        await _fixture.IdleAsync();

        // 回覆讓討論串依新郵件的時間排在最上方；已看過的回到它最後一封郵件的位置
        Assert.Equal([replied.Thread, newer.Thread, seen.Thread], (await _fixture.ListAsync(inbox)).Select(i => i.Id));
        Assert.Equal([seen.Thread], (await _fixture.Service.ListActiveAsync(Token)).Select(r => r.Thread));
        Assert.Equal([seen.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Reminders))).Select(i => i.Id));
    }

    private static int InboxThreads(MailboxDirectory directory, ReminderMailbox mailbox) =>
        directory.Accounts.Single(a => a.Account.Id == mailbox.Account).Folders.Single(f => f.Id == mailbox.Inbox).Counts.Total;
}
