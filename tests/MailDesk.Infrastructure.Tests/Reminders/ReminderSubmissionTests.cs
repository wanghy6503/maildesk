using MailDesk.Core.Reminders;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>
/// 撰寫時「若沒有回覆就提醒我」：凍結時記錄，提交被接受之後才生效（回覆以來源的討論串、新信等寄件副本同步下來）；
/// 返回草稿、提交失敗與捨棄都不留下提醒。
/// </summary>
public sealed class ReminderSubmissionTests : IAsyncDisposable
{
    private static readonly SubmissionError Rejected = new("Server", "RecipientRejected", "RCPT 550 5.1.1");

    private readonly ReminderFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_reminder_requested_for_a_reply_takes_effect_only_after_the_submission_is_accepted()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage source = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "reply-1@example.com", ReminderRequest.After(TimeSpan.FromDays(2)), source);
        await _fixture.IdleAsync();
        Assert.Null(await _fixture.RowAsync(source.Thread));
        Assert.Equal(1L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request WHERE accepted_at IS NULL"));

        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(10));
        await _fixture.AcceptAsync(submission);

        ThreadReminder reminder = (await _fixture.Service.GetAsync(source.Thread, Token))!;
        Assert.Equal(ReminderState.Pending, reminder.State);
        Assert.Equal("reply-1@example.com", reminder.MessageId);
        Assert.Equal(ReminderFixture.Start.AddMinutes(10).AddDays(2), reminder.DueAt);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(source.Thread));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request"));

        await _fixture.AdvanceAsync(TimeSpan.FromDays(2));
        Assert.Equal("fired", (await _fixture.RowAsync(source.Thread))?.State);
    }

    [Fact]
    public async Task Returning_to_draft_leaves_no_reminder()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage source = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "reply-2@example.com", ReminderRequest.After(TimeSpan.FromDays(1)), source);

        Assert.True((await _fixture.Sending.ReturnToDraftAsync(submission, Token)).Succeeded);
        await _fixture.IdleAsync();

        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request"));
        Assert.Null(await _fixture.RowAsync(source.Thread));
    }

    [Fact]
    public async Task A_failed_submission_creates_no_reminder_and_discarding_it_drops_the_request()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage source = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "reply-3@example.com", ReminderRequest.After(TimeSpan.FromHours(1)), source);
        Assert.IsType<SubmissionStarted>(await _fixture.Sending.BeginAsync(submission, Token));

        await _fixture.Sending.RecordResultAsync(
            submission,
            new SubmissionPermanentFailure(SubmissionAttentionReason.RecipientsRejected, Rejected, [], "550 5.1.1 Recipient address rejected"));
        await _fixture.AdvanceAsync(TimeSpan.FromHours(2));

        Assert.Null(await _fixture.RowAsync(source.Thread));
        Assert.Equal(1L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request WHERE accepted_at IS NULL"));

        Assert.True((await _fixture.Sending.DiscardAsync(submission, Token)).Succeeded);
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request"));
    }

    [Fact]
    public async Task A_new_message_gets_its_reminder_when_the_sent_copy_arrives()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "new-1@example.com", ReminderRequest.After(TimeSpan.FromDays(1)), source: null);
        await _fixture.AcceptAsync(submission);
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder"));
        Assert.Equal(1L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request WHERE accepted_at IS NOT NULL"));

        // 寄件副本在提交被接受之後才同步下來；之後保留期限刪除了寄送，要求仍在
        await _fixture.WriteAsync(t => Dapper.SqlMapper.Execute(t.Connection, "DELETE FROM submission", transaction: t.Transaction));
        StoredMessage copy = await _fixture.DeliverAsync(mailbox, mailbox.Sent, minute: 1, from: "me@example.com", messageId: "new-1@example.com");
        await _fixture.IdleAsync();

        ThreadReminder reminder = (await _fixture.Service.GetAsync(copy.Thread, Token))!;
        Assert.Equal(ReminderState.Pending, reminder.State);
        Assert.Equal(ReminderFixture.Start.AddDays(1), reminder.DueAt);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(copy.Thread));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request"));
    }

    [Fact]
    public async Task A_reply_that_arrives_before_the_sent_copy_means_there_is_nothing_to_remind()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "new-2@example.com", ReminderRequest.After(TimeSpan.FromDays(1)), source: null);
        await _fixture.AcceptAsync(submission);

        // 回覆比寄件副本早到：它以 In-Reply-To 指向自己那封郵件，寄件副本隨後歸入同一個討論串
        await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 30, messageId: "answer@example.org", references: ["<new-2@example.com>"]);
        StoredMessage copy = await _fixture.DeliverAsync(mailbox, mailbox.Sent, minute: 1, from: "me@example.com", messageId: "new-2@example.com");
        await _fixture.IdleAsync();

        Assert.Null(await _fixture.Service.GetAsync(copy.Thread, Token));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder"));
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder_request"));
    }

    [Fact]
    public async Task A_custom_time_is_kept_and_takes_effect_with_the_accepted_submission()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage source = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        DateTimeOffset due = ReminderFixture.Start.AddDays(4).AddHours(3);
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "reply-4@example.com", ReminderRequest.At(due), source);

        await _fixture.AdvanceAsync(TimeSpan.FromHours(5));
        await _fixture.AcceptAsync(submission);

        Assert.Equal(due, (await _fixture.Service.GetAsync(source.Thread, Token))!.DueAt);
    }

    [Fact]
    public async Task The_request_survives_a_restart_between_acceptance_and_activation()
    {
        await _fixture.StartAsync();
        ReminderMailbox mailbox = await _fixture.MailboxAsync();
        StoredMessage source = await _fixture.DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        SubmissionId submission = await _fixture.SubmitAsync(mailbox, "reply-5@example.com", ReminderRequest.After(TimeSpan.FromDays(1)), source);

        // 提醒的服務停止時被接受（像是當機前最後一個交易）：重新啟動時才建立提醒
        await _fixture.Service.StopAsync(Token);
        Assert.IsType<SubmissionStarted>(await _fixture.Sending.BeginAsync(submission, Token));
        Assert.True((await _fixture.Sending.RecordResultAsync(submission, new SubmissionAccepted(null))).Succeeded);
        Assert.Equal(0L, await _fixture.ReadAsync<long>("SELECT count(*) FROM reminder"));

        await _fixture.RestartAsync(downtime: TimeSpan.FromMinutes(1));

        Assert.Equal("pending", (await _fixture.RowAsync(source.Thread))?.State);
        Assert.Equal(1, await _fixture.PendingSchedulesAsync(source.Thread));
    }
}
