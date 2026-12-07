using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Reminders;
using MailDesk.Core.Sending;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.ActivityDetails;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Outbox;
using MailDesk.Presentation.Tests.Reminders;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Outbox.OutboxTest;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>郵件的來源：待寄匣（結果待確認、需要處理、還原、寄件副本失敗、錯過的延後寄送）、失敗的郵件操作與已觸發的提醒。</summary>
public sealed class MailAttentionSourceTests
{
    [Fact]
    public async Task A_send_with_an_unknown_outcome_is_a_first_item_whose_action_opens_the_outbox_on_its_row()
    {
        using var outbox = new OutboxHarness();
        await outbox.StartAsync(Entry(1, SubmissionState.Queued), Entry(2, SubmissionState.OutcomeUnknown, subject: "季報"));
        FocusTarget? requested = null;
        outbox.Workspace.Focus.FocusRequested += (_, target) => requested = target;

        AttentionItem item = Assert.Single(outbox.Attention.Items);
        Assert.Equal(SendCoordinator.AttentionItem(new SubmissionId(2)), item.Key);
        Assert.Equal("季報", item.Title);
        Assert.Equal(AttentionPriority.DataAtRisk, item.Priority);
        Assert.Equal("開啟待寄匣", item.PrimaryAction.Label);
        Assert.False(item.CanDismiss);

        outbox.Attention.Invoke(item.PrimaryAction);

        Assert.True(outbox.Workspace.IsOutboxShown);
        Assert.Equal(2, outbox.Outbox.SelectedRow?.Id.Value);
        Assert.Equal(FocusRegion.List, requested?.Region);
    }

    [Fact]
    public async Task Sends_set_aside_by_a_restore_come_first_and_other_failures_follow_by_time()
    {
        using var outbox = new OutboxHarness();
        await outbox.StartAsync(
            Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed, Delayed()),
            Entry(2, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored),
            Entry(3, SubmissionState.Accepted, copy: SentCopyState.Failed));

        Assert.Equal(
            [AttentionPriority.DataAtRisk, AttentionPriority.Normal, AttentionPriority.Normal],
            outbox.Attention.Items.Select(item => item.Priority));
        Assert.Equal(SendCoordinator.AttentionItem(new SubmissionId(2)), outbox.Attention.Items[0].Key);

        // 寄件副本失敗以被接受的時間為準，比錯過排程（凍結的時間）新
        Assert.Equal(SendCoordinator.AttentionItem(new SubmissionId(3)), outbox.Attention.Items[1].Key);
    }

    [Fact]
    public async Task The_description_of_a_send_item_is_its_status_and_account()
    {
        using var outbox = new OutboxHarness();
        await outbox.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed, Delayed()));

        AttentionItem item = Assert.Single(outbox.Attention.Items);
        OutboxRowViewModel row = Assert.Single(outbox.Outbox.Rows);
        Assert.Equal($"{row.Status}（{row.Account}）", item.Description);
    }

    [Fact]
    public async Task A_send_item_disappears_once_the_send_no_longer_needs_attention()
    {
        using var outbox = new OutboxHarness();
        await outbox.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        outbox.Reader.Set(Entry(1, SubmissionState.Accepted, copy: SentCopyState.Done));
        await outbox.Outbox.CurrentLoad;

        Assert.Empty(outbox.Attention.Items);
    }

    [Fact]
    public async Task A_failed_batch_is_one_item_even_across_accounts_and_its_action_opens_the_activity_details()
    {
        using var activity = new ActivityHarness();
        await activity.ActivateAsync();

        await activity.SetAsync(
            Activities.Failed(7, Mail.Work, "FolderNotFound", canRetry: false, threads: [1]),
            Activities.Failed(7, Mail.Personal, "FolderNotFound", canRetry: false, threads: [2]));

        AttentionItem item = Assert.Single(activity.Attention.Items);
        Assert.Equal(ActivityViewModel.AttentionItem(7), item.Key);
        Assert.Equal(ActivityText.Batch(activity.Log.Batches[0]), item.Title);
        Assert.Contains("青嶼科技", item.Description, StringComparison.Ordinal);
        Assert.Equal(Activities.Created, item.OccurredAt);
        Assert.False(activity.ViewModel.IsOpen);

        activity.Attention.Invoke(item.PrimaryAction);

        Assert.True(activity.ViewModel.IsOpen);
    }

    [Fact]
    public async Task A_failed_local_archive_upload_arrives_through_the_activity_details_without_a_second_registration()
    {
        using var activity = new ActivityHarness();
        await activity.ActivateAsync();

        // 上傳的批次識別碼是要求識別碼的負數，動作名稱是上傳，沒有受影響的討論串
        await activity.SetAsync(new ActivityBatch(-3, Mail.Work, "Upload", 2, Activities.Created, ActivityBatchState.Failed, new ActivityError("Server", "QuotaExceeded", null), true, []));

        AttentionItem item = Assert.Single(activity.Attention.Items);
        Assert.Equal(ActivityViewModel.AttentionItem(-3), item.Key);
        Assert.Equal(1, activity.Attention.Count);
    }

    [Fact]
    public async Task A_fired_reminder_is_an_item_whose_action_opens_its_conversation()
    {
        using var culture = CultureScope.Chinese();
        using var reminders = new ReminderHarness();
        ThreadReminder fired = reminders.Service.Fired(new ThreadId(5));
        reminders.Service.Reminders[fired.Thread] = fired;
        reminders.Service.Reminders[new ThreadId(6)] = reminders.Service.Pending(new ThreadId(6), FixedTimeProvider.Thursday.AddDays(1));

        await reminders.StartAsync();

        AttentionItem item = Assert.Single(reminders.Attention.Items);
        Assert.Equal("reminder:5", item.Key);
        Assert.Equal(fired.FiredAt, item.OccurredAt);
        Assert.Equal("開啟郵件", item.PrimaryAction.Label);
        reminders.Attention.Invoke(item.PrimaryAction);
        Assert.Equal([new ThreadId(5)], reminders.Shown);
    }

}
