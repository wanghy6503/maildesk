using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Snooze;

/// <summary>
/// 稍後處理的服務在時間推移下的行為：到期喚回、關機或睡眠跨過喚回時間時在啟動與恢復時立即喚回並記為延遲、
/// 收到別人的新郵件時提早喚回（自己與自己的身分寄出的不算、設定關閉時不算）、喚回時經操作日誌標為未讀，
/// 以及取消、改時間、復原與重新啟動後的狀態；稍後處理中的討論串恰好有一個等待中的喚回排程。
/// </summary>
public sealed class SnoozeServiceTests : IDisposable
{
    private readonly SnoozeFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_snoozed_conversation_wakes_up_when_its_time_comes_and_is_marked_unread_through_the_operation_log()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, PlacementFlagSet.Seen);
        var changed = new List<ThreadId>();
        _fixture.Service.Changed += (_, e) => changed.AddRange(e.Threads);

        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(3), Token);
        Assert.Equal(("snoozed", (string?)null, false), await _fixture.RowAsync(message.Thread));
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(message.Thread));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(3) - TimeSpan.FromMinutes(1));
        Assert.Equal("snoozed", (await _fixture.RowAsync(message.Thread))?.State);

        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(("woken", (string?)"due", true), await _fixture.RowAsync(message.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(message.Thread));
        Assert.Equal(1, await _fixture.ReadAsync<long>("SELECT is_unread FROM message WHERE id = @id", new { id = message.Id.Value }));
        Assert.Equal(
            [("MarkUnread", "automatic")],
            await _fixture.QueryAsync<(string, string)>("SELECT action, source FROM operation_batch ORDER BY id"));
        Assert.Equal([message.Thread, message.Thread], changed);
    }

    [Fact]
    public async Task A_wake_up_missed_while_the_app_was_closed_happens_at_start_and_is_marked_late()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, PlacementFlagSet.Seen);
        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(1), Token);

        await _fixture.RestartAsync(downtime: TimeSpan.FromHours(10));

        Assert.Equal(("woken", (string?)"late", true), await _fixture.RowAsync(message.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(message.Thread));
        Assert.Equal(1, await _fixture.ReadAsync<long>("SELECT is_unread FROM message WHERE id = @id", new { id = message.Id.Value }));
        ThreadSnooze? snooze = await _fixture.Service.GetAsync(message.Thread, Token);
        Assert.Equal(SnoozeWakeReason.Late, snooze?.WakeReason);
        Assert.Equal(SnoozeFixture.Start.AddHours(1), snooze?.WakeAt);
        Assert.Equal(SnoozeFixture.Start.AddHours(10), snooze?.WokenAt);
    }

    [Fact]
    public async Task Late_wake_ups_are_listed_until_the_conversation_is_opened_or_snoozed_again()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage opened = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        StoredMessage again = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1);
        StoredMessage onTime = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 2);
        await _fixture.Service.SnoozeAsync([onTime.Thread], SnoozeFixture.Start.AddMinutes(30), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(30));
        await _fixture.Service.SnoozeAsync([opened.Thread, again.Thread], SnoozeFixture.Start.AddHours(1), Token);
        Assert.Empty(await _fixture.Service.ListLateWakesAsync(Token));

        await _fixture.RestartAsync(downtime: TimeSpan.FromHours(10));

        IReadOnlyList<ThreadSnooze> late = await _fixture.Service.ListLateWakesAsync(Token);
        Assert.Equal(
            new[] { opened.Thread.Value, again.Thread.Value }.Order(),
            late.Select(snooze => snooze.Thread.Value).Order());
        Assert.All(late, snooze => Assert.Equal((SnoozeWakeReason?)SnoozeWakeReason.Late, snooze.WakeReason));
        Assert.All(late, snooze => Assert.Equal(SnoozeFixture.Start.AddHours(1), snooze.WakeAt));

        await _fixture.Service.ClearWakeOrderAsync(opened.Thread, Token);
        await _fixture.Service.SnoozeAsync([again.Thread], _fixture.Clock.GetUtcNow().AddDays(1), Token);

        Assert.Empty(await _fixture.Service.ListLateWakesAsync(Token));
    }

    [Fact]
    public async Task A_wake_up_missed_while_the_computer_slept_happens_on_resume_and_is_marked_late()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddMinutes(30), Token);

        await _fixture.SleepAndResumeAsync(TimeSpan.FromHours(2));

        Assert.Equal(("woken", (string?)"late", true), await _fixture.RowAsync(message.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(message.Thread));
    }

    [Fact]
    public async Task A_new_message_from_someone_else_wakes_the_conversation_early()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage original = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, PlacementFlagSet.Seen);
        await _fixture.Service.SnoozeAsync([original.Thread], SnoozeFixture.Start.AddDays(1), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        StoredMessage reply = await _fixture.ArriveReplyAsync(mailbox, original, from: "bob@example.org");
        await _fixture.IdleAsync();

        Assert.Equal(original.Thread, reply.Thread);
        Assert.Equal(("woken", (string?)"reply", true), await _fixture.RowAsync(original.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(original.Thread));
        Assert.Equal(1, await _fixture.ReadAsync<long>("SELECT count(*) FROM schedule WHERE kind = 'snooze' AND state = 'cancelled'"));
        Assert.Equal(0, await _fixture.ReadAsync<long>("SELECT reply_pending FROM snooze WHERE thread_id = @id", new { id = original.Thread.Value }));
    }

    [Fact]
    public async Task A_message_sent_by_the_account_or_one_of_its_identities_does_not_wake_the_conversation()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO identity (account_id, address, sort_order, created_at) VALUES (@account, 'alias@example.com', 1, 0)",
            new { account = mailbox.Account.Value },
            t.Transaction));
        StoredMessage original = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        await _fixture.Service.SnoozeAsync([original.Thread], SnoozeFixture.Start.AddDays(1), Token);

        await _fixture.ArriveReplyAsync(mailbox, original, from: "ME@example.com");
        await _fixture.ArriveReplyAsync(mailbox, original, from: "alias@example.com");
        await _fixture.IdleAsync();

        Assert.Equal("snoozed", (await _fixture.RowAsync(original.Thread))?.State);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(original.Thread));
    }

    [Fact]
    public async Task With_wake_on_reply_turned_off_a_new_message_does_not_wake_the_conversation_and_the_time_still_does()
    {
        await _fixture.StartAsync();
        Assert.True(_fixture.Service.WakesOnReply);
        _fixture.Service.SetWakesOnReply(false);
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage original = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        await _fixture.Service.SnoozeAsync([original.Thread], SnoozeFixture.Start.AddHours(2), Token);

        await _fixture.ArriveReplyAsync(mailbox, original, from: "bob@example.org");
        await _fixture.IdleAsync();

        Assert.False(_fixture.Service.WakesOnReply);
        Assert.Equal("snoozed", (await _fixture.RowAsync(original.Thread))?.State);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(2));

        Assert.Equal(("woken", (string?)"due", true), await _fixture.RowAsync(original.Thread));
    }

    [Fact]
    public async Task A_reply_that_lands_only_in_the_trash_or_arrives_during_backfill_does_not_wake_the_conversation()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage original = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        await _fixture.Service.SnoozeAsync([original.Thread], SnoozeFixture.Start.AddDays(1), Token);

        await _fixture.ArriveReplyAsync(mailbox, original, from: "bob@example.org", folder: mailbox.Trash);
        await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 5, replyTo: original, from: "carol@example.org");
        await _fixture.IdleAsync();

        Assert.Equal("snoozed", (await _fixture.RowAsync(original.Thread))?.State);
    }

    [Fact]
    public async Task Changing_the_time_of_a_snoozed_conversation_keeps_exactly_one_pending_schedule()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);

        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(1), Token);
        SnoozeChange again = await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(5), Token);
        SnoozeChange same = await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(5), Token);

        Assert.Equal([message.Thread], again.Changed);
        Assert.Equal(SnoozeFixture.Start.AddHours(1), again.Restores.Single().Previous?.WakeAt);
        Assert.Empty(same.Changed);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(message.Thread));
        Assert.Equal(
            SnoozeFixture.Start.AddHours(5).ToUnixTimeMilliseconds(),
            await _fixture.ReadAsync<long>("SELECT due_at FROM schedule WHERE kind = 'snooze' AND state = 'pending'"));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));
        Assert.Equal("snoozed", (await _fixture.RowAsync(message.Thread))?.State);
    }

    [Fact]
    public async Task Unsnoozing_returns_the_conversation_without_marking_it_unread_and_cancels_the_schedule()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage snoozed = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0, PlacementFlagSet.Seen);
        StoredMessage other = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1);
        await _fixture.Service.SnoozeAsync([snoozed.Thread], SnoozeFixture.Start.AddHours(1), Token);

        SnoozeChange change = await _fixture.Service.UnsnoozeAsync([snoozed.Thread, other.Thread], Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(2));

        Assert.Equal([snoozed.Thread], change.Changed);
        Assert.Null(await _fixture.RowAsync(snoozed.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(snoozed.Thread));
        Assert.Equal(0, await _fixture.ReadAsync<long>("SELECT is_unread FROM message WHERE id = @id", new { id = snoozed.Id.Value }));
        Assert.Equal(0, await _fixture.ReadAsync<long>("SELECT count(*) FROM operation_batch"));
    }

    [Fact]
    public async Task Undo_restores_the_state_before_snoozing_and_before_unsnoozing()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);

        SnoozeChange snooze = await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(1), Token);
        await _fixture.Service.UndoAsync(snooze, Token);
        Assert.Null(await _fixture.RowAsync(message.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(message.Thread));

        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(4), Token);
        SnoozeChange unsnooze = await _fixture.Service.UnsnoozeAsync([message.Thread], Token);
        await _fixture.Service.UndoAsync(unsnooze, Token);

        ThreadSnooze? restored = await _fixture.Service.GetAsync(message.Thread, Token);
        Assert.Equal(SnoozeState.Snoozed, restored?.State);
        Assert.Equal(SnoozeFixture.Start.AddHours(4), restored?.WakeAt);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(message.Thread));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(4));
        Assert.Equal(("woken", (string?)"due", true), await _fixture.RowAsync(message.Thread));
    }

    [Fact]
    public async Task Undoing_a_snooze_of_a_woken_conversation_restores_its_wake_up_order()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(1), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));
        ThreadSnooze? woken = await _fixture.Service.GetAsync(message.Thread, Token);

        SnoozeChange again = await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddDays(1), Token);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(message.Thread));
        await _fixture.Service.UndoAsync(again, Token);

        Assert.Equal(woken, await _fixture.Service.GetAsync(message.Thread, Token));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(message.Thread));
    }

    [Fact]
    public async Task Restarting_keeps_snoozed_and_woken_states_with_exactly_one_pending_schedule_per_snoozed_conversation()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage later = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        StoredMessage sooner = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1);
        await _fixture.Service.SnoozeAsync([later.Thread], SnoozeFixture.Start.AddHours(3), Token);
        await _fixture.Service.SnoozeAsync([sooner.Thread], SnoozeFixture.Start.AddHours(1), Token);
        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));

        await _fixture.RestartAsync(downtime: TimeSpan.FromMinutes(10));

        Assert.Equal(("snoozed", (string?)null, false), await _fixture.RowAsync(later.Thread));
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(later.Thread));
        Assert.Equal(("woken", (string?)"due", true), await _fixture.RowAsync(sooner.Thread));
        Assert.Equal(0, await _fixture.PendingSchedulesAsync(sooner.Thread));
        Assert.Equal([sooner.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.UnifiedInbox))).Select(t => t.Id));
        Assert.Equal([later.Thread], (await _fixture.ListAsync(new MailboxView(MailboxViewKind.Snoozed))).Select(t => t.Id));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(2) - TimeSpan.FromMinutes(10));
        Assert.Equal(("woken", (string?)"due", true), await _fixture.RowAsync(later.Thread));
    }

    [Fact]
    public async Task Clearing_the_wake_up_order_keeps_the_conversation_woken_and_does_nothing_for_others()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        StoredMessage plain = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 1);
        await _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start.AddHours(1), Token);
        await _fixture.Service.ClearWakeOrderAsync(message.Thread, Token);
        Assert.Equal(("snoozed", (string?)null, false), await _fixture.RowAsync(message.Thread));

        await _fixture.AdvanceAsync(TimeSpan.FromHours(1));
        await _fixture.Service.ClearWakeOrderAsync(message.Thread, Token);
        await _fixture.Service.ClearWakeOrderAsync(plain.Thread, Token);

        Assert.Equal(("woken", (string?)"due", false), await _fixture.RowAsync(message.Thread));
        Assert.Null(await _fixture.RowAsync(plain.Thread));
    }

    [Fact]
    public async Task Snoozing_needs_a_time_in_the_future_and_skips_conversations_that_do_not_exist()
    {
        await _fixture.StartAsync();
        SnoozeMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage message = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _fixture.Service.SnoozeAsync([message.Thread], SnoozeFixture.Start, Token));
        SnoozeChange change = await _fixture.Service.SnoozeAsync([new ThreadId(999_999), message.Thread], SnoozeFixture.Start.AddMinutes(5), Token);

        Assert.Equal([message.Thread], change.Changed);
        Assert.Null(change.Restores.Single().Previous);
    }
}
