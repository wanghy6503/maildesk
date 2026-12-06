using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>
/// 提醒的服務在時間推移下的行為：到期觸發、收到別人的回覆時自動取消（自己與自己的身分寄出的不算）、
/// 錯過的期限在啟動與恢復時觸發、觸發前已有回覆時不觸發；「取消提醒」與「已看過」是不同的動作；
/// 重新啟動後狀態不變，等待中的提醒恰好有一個等待中的期限排程。
/// </summary>
public sealed class ReminderServiceTests : IAsyncDisposable
{
    private readonly ReminderFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_reminder_fires_when_it_is_due_and_nobody_has_replied()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        var changed = new List<ThreadId>();
        _fixture.Service.Changed += (_, e) => changed.AddRange(e.Threads);

        Assert.Equal(ReminderSetStatus.Set, await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(2), Token));
        Assert.Equal(("pending", false, false), await _fixture.RowAsync(mine.Thread));
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(mine.Thread));

        await _fixture.AdvanceAsync(TimeSpan.FromDays(2) - TimeSpan.FromMinutes(1));
        Assert.Equal("pending", (await _fixture.RowAsync(mine.Thread))?.State);

        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(("fired", false, true), await _fixture.RowAsync(mine.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(mine.Thread));
        ThreadReminder reminder = (await _fixture.Service.GetAsync(mine.Thread, Token))!;
        Assert.True(reminder.NeedsAttention);
        Assert.Equal(ReminderFixture.Start.AddDays(2), reminder.FiredAt);
        Assert.Equal([mine.Thread, mine.Thread], changed);
    }

    [Fact]
    public async Task A_reply_from_someone_else_cancels_the_reminder_and_its_schedule()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);
        var changed = new List<ThreadId>();
        _fixture.Service.Changed += (_, e) => changed.AddRange(e.Threads);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(3));
        StoredMessage reply = await _fixture.ArriveReplyAsync(mailbox, mine, "alice@example.com");
        await _fixture.IdleAsync();

        Assert.Equal(mine.Thread, reply.Thread);
        Assert.Equal(("replied", false, false), await _fixture.RowAsync(mine.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(mine.Thread));
        Assert.Null(await _fixture.Service.GetAsync(mine.Thread, Token));
        Assert.Equal([mine.Thread], changed);

        await _fixture.AdvanceAsync(TimeSpan.FromDays(1));
        Assert.Equal("replied", (await _fixture.RowAsync(mine.Thread))?.State);
    }

    [Fact]
    public async Task Mail_from_myself_or_my_identities_does_not_count_as_a_reply()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        await _fixture.AliasAsync(mailbox, "sales@example.com");
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));
        await _fixture.ArriveReplyAsync(mailbox, mine, "me@example.com");
        await _fixture.ArriveReplyAsync(mailbox, mine, "Sales <SALES@example.com>");
        await _fixture.IdleAsync();
        Assert.Equal("pending", (await _fixture.RowAsync(mine.Thread))?.State);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(mine.Thread));

        await _fixture.AdvanceAsync(TimeSpan.FromDays(1));

        Assert.Equal("fired", (await _fixture.RowAsync(mine.Thread))?.State);
    }

    [Fact]
    public async Task A_reminder_missed_while_the_app_was_closed_fires_at_start()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);

        await _fixture.RestartAsync(downtime: TimeSpan.FromDays(3));

        Assert.Equal(("fired", false, true), await _fixture.RowAsync(mine.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(mine.Thread));
        Assert.Equal(ReminderFixture.Start.AddDays(3), (await _fixture.Service.GetAsync(mine.Thread, Token))!.FiredAt);
    }

    [Fact]
    public async Task A_reminder_missed_during_sleep_fires_on_resume()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddHours(8), Token);

        await _fixture.SleepAndResumeAsync(TimeSpan.FromHours(12));

        Assert.Equal("fired", (await _fixture.RowAsync(mine.Thread))?.State);
    }

    [Fact]
    public async Task A_reply_written_before_the_due_time_by_another_path_keeps_a_missed_reminder_from_firing()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);

        // 回補寫入的回覆不是新到達的郵件，不會立即自動取消；期限到了時仍先檢查
        await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 90, replyTo: mine);
        await _fixture.IdleAsync();
        Assert.Equal("pending", (await _fixture.RowAsync(mine.Thread))?.State);

        await _fixture.RestartAsync(downtime: TimeSpan.FromDays(2));

        Assert.Equal("replied", (await _fixture.RowAsync(mine.Thread))?.State);
        Assert.Null(await _fixture.Service.GetAsync(mine.Thread, Token));
    }

    [Fact]
    public async Task An_older_message_from_someone_else_in_the_conversation_is_not_a_reply()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddHours(2), Token);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(2));

        Assert.Equal("fired", (await _fixture.RowAsync(mine.Thread))?.State);
    }

    [Fact]
    public async Task A_reminder_can_only_be_set_when_the_last_message_is_mine()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage theirs = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 10, replyTo: mine);

        Assert.Equal(ReminderSetStatus.NotFromMe, await _fixture.Service.SetAsync(theirs.Thread, ReminderFixture.Start.AddDays(1), Token));
        Assert.Equal(ReminderSetStatus.NotFound, await _fixture.Service.SetAsync(new ThreadId(424242), ReminderFixture.Start.AddDays(1), Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _fixture.Service.SetAsync(theirs.Thread, ReminderFixture.Start, Token));

        Assert.Null(await _fixture.RowAsync(theirs.Thread));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM schedule WHERE kind = 'reminder'"));
    }

    [Fact]
    public async Task Cancelling_deletes_the_reminder_while_marking_it_seen_only_clears_the_attention_and_the_order()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage first = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage second = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage waiting = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(first.Thread, ReminderFixture.Start.AddHours(1), Token);
        await _fixture.Service.SetAsync(second.Thread, ReminderFixture.Start.AddHours(1), Token);
        await _fixture.Service.SetAsync(waiting.Thread, ReminderFixture.Start.AddDays(5), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        // 已看過只作用在已觸發而未看過的提醒；提醒保留
        Assert.Equal([first.Thread], await _fixture.Service.MarkSeenAsync([first.Thread, waiting.Thread], Token));
        Assert.Equal(("fired", true, false), await _fixture.RowAsync(first.Thread));
        ThreadReminder seen = (await _fixture.Service.GetAsync(first.Thread, Token))!;
        Assert.False(seen.NeedsAttention);
        Assert.True(seen.IsActive);
        Assert.Empty(await _fixture.Service.MarkSeenAsync([first.Thread], Token));

        // 取消提醒刪除已觸發與等待中的提醒，等待中的期限排程隨之取消
        Assert.Equal([second.Thread, waiting.Thread], await _fixture.Service.CancelAsync([second.Thread, waiting.Thread], Token));
        Assert.Null(await _fixture.RowAsync(second.Thread));
        Assert.Null(await _fixture.RowAsync(waiting.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(waiting.Thread));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM schedule WHERE kind = 'reminder' AND state = 'pending'"));
        Assert.Empty(await _fixture.Service.CancelAsync([second.Thread], Token));

        Assert.Equal([first.Thread], (await _fixture.Service.ListActiveAsync(Token)).Select(r => r.Thread));
    }

    [Fact]
    public async Task After_a_restart_the_state_is_unchanged_and_each_pending_reminder_has_exactly_one_schedule()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage first = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage second = await _fixture.ConversationEndingWithMineAsync(mailbox);
        StoredMessage fired = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(first.Thread, ReminderFixture.Start.AddDays(1), Token);
        await _fixture.Service.SetAsync(first.Thread, ReminderFixture.Start.AddDays(3), Token);
        await _fixture.Service.SetAsync(second.Thread, ReminderFixture.Start.AddDays(2), Token);
        await _fixture.Service.SetAsync(fired.Thread, ReminderFixture.Start.AddMinutes(30), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        await _fixture.RestartAsync(downtime: TimeSpan.FromHours(1));

        Assert.Equal(1, await _fixture.PendingSchedulesAsync(first.Thread));
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(second.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(fired.Thread));
        Assert.Equal(("fired", false, true), await _fixture.RowAsync(fired.Thread));
        Assert.Equal(1L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder WHERE thread_id = @id", new { id = first.Thread.Value }));
        IReadOnlyList<ThreadReminder> active = await _fixture.Service.ListActiveAsync(Token);
        Assert.Equal([fired.Thread, second.Thread, first.Thread], active.Select(r => r.Thread));
        Assert.Equal(ReminderFixture.Start.AddDays(3), active[2].DueAt);

        // 每個等待中的提醒都恰好有一個等待中的期限排程，到期時間就是期限
        Assert.Equal(
            await _fixture.QueryAsync<(long, long)>("SELECT id, due_at FROM reminder WHERE state = 'pending' ORDER BY id"),
            await _fixture.QueryAsync<(long, long)>("SELECT owner_id, due_at FROM schedule WHERE kind = 'reminder' AND state = 'pending' ORDER BY owner_id"));

        await _fixture.AdvanceAsync(TimeSpan.FromDays(3));
        Assert.Equal("fired", (await _fixture.RowAsync(first.Thread))?.State);
        Assert.Equal("fired", (await _fixture.RowAsync(second.Thread))?.State);
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_reminders_and_their_schedules()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage mine = await _fixture.ConversationEndingWithMineAsync(mailbox);
        await _fixture.Service.SetAsync(mine.Thread, ReminderFixture.Start.AddDays(1), Token);

        await _fixture.WriteAsync(t => _fixture.Store.DeleteAccount(t, mailbox.Account));

        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder"));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM schedule WHERE kind = 'reminder'"));
    }
}
