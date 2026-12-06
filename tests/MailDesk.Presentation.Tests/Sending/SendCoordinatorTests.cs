using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.Commands;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;
using FakeComposeEditor = MailDesk.Presentation.Tests.Compose.Editor.FakeComposeEditor;

namespace MailDesk.Presentation.Tests.Sending;

/// <summary>
/// 寄送的協調：阻擋與警告的對話框與焦點、等待附件的唯讀與逾時、以檢查時的修訂凍結、倒數的立即寄送與取消
/// （取消以服務的結果為準）、延後寄送、寄送並封存，以及寄送結果的回報。
/// </summary>
public sealed class SendCoordinatorTests : IDisposable
{
    private readonly SendingHarness _harness = new();
    private readonly UiCultureScope _culture = new("zh-TW");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _harness.Dispose();
        _culture.Dispose();
    }

    public static TheoryData<SendBlocker, string, string> Blockers => new()
    {
        { new SendBlocker(SendBlockerKind.NoIdentity), "請選擇寄件者。", "Identity" },
        { new SendBlocker(SendBlockerKind.IdentityUnavailable), "寄件者無法使用：這個身分已被刪除，或它的帳號已停用或移除。請選擇其他寄件者。", "Identity" },
        { new SendBlocker(SendBlockerKind.NoRecipients), "請至少輸入一位收件者、副本或密件副本。", "To" },
        { new SendBlocker(SendBlockerKind.InvalidAddress, "bob@"), "「bob@」不是正確的電子郵件位址。", "To" },
        { new SendBlocker(SendBlockerKind.InvalidAddress, "carol@"), "「carol@」不是正確的電子郵件位址。", "Cc" },
        { new SendBlocker(SendBlockerKind.NonAsciiAddress, "陳@example.com"), "無法寄到「陳@example.com」：不支援本機部分有非英文字元的位址。", "Bcc" },
        { new SendBlocker(SendBlockerKind.FailedAttachment, Attachment: new SendCheckAttachment(9, "report.pdf", DraftAttachmentState.Failed, 0, false)), "附件「report.pdf」沒有加入成功，請重試或移除它。", "Attachments" },
        { new SendBlocker(SendBlockerKind.AttachmentsTooLarge), "附件的總大小超過 25 MB 的上限。", "Attachments" },
    };

    [Theory]
    [MemberData(nameof(Blockers))]
    public async Task A_blocker_shows_the_first_error_with_edit_message_and_moves_focus_to_the_field_with_the_problem(SendBlocker blocker, string message, string focus)
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        var addresses = new DraftAddresses(
            [new EmailAddress(null, "bob@")],
            [new EmailAddress(null, "carol@")],
            [new EmailAddress(null, "陳@example.com")]);
        _harness.Freezer.Preparations.Add(SendingTest.Blocked(blocker, addresses));
        List<string> focused = [];
        compose.FocusRequested += (_, target) => focused.Add(target.ToString());
        compose.Recipients.FocusRequested += (_, kind) => focused.Add(kind.ToString());

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Dialogs.Shown.Count == 1);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[0].Dialog;
        _harness.Dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));

        Assert.False(await send);
        Assert.Equal(("無法寄送", message, "編輯郵件"), (dialog.Title, dialog.Message, dialog.PrimaryText));
        Assert.Equal([focus], focused);
        Assert.Empty(_harness.Freezer.Freezes);
    }

    [Fact]
    public async Task Warnings_are_listed_together_and_cancel_is_the_default_that_keeps_the_draft_open()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Warned(
            new SendWarning(SendWarningKind.EmptySubject),
            new SendWarning(SendWarningKind.MissingAttachment),
            new SendWarning(SendWarningKind.UnfilledVariables, 2)));

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Dialogs.Shown.Count == 1);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[0].Dialog;
        _harness.Dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        Assert.False(await send);
        Assert.Equal(("仍要寄送嗎？", "仍要寄送", "取消", ConfirmationChoice.Cancel), (dialog.Title, dialog.PrimaryText, dialog.CancelText, dialog.DefaultChoice));
        Assert.Equal(
            string.Join(Environment.NewLine, "主旨是空的。", "內容提到附件，但郵件沒有附加任何檔案。", "還有 2 個範本欄位沒有填寫。"),
            dialog.Message);
        Assert.Empty(_harness.Freezer.Freezes);
    }

    [Fact]
    public async Task The_reminder_chosen_in_the_compose_view_is_frozen_with_the_submission()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        compose.Reminder.Choose(ReminderChoice.ThreeDays);

        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal(TimeSpan.FromDays(3), Assert.Single(_harness.Freezer.Freezes).Reminder?.Delay);
    }

    [Fact]
    public async Task Send_anyway_freezes_the_draft_at_the_checked_revision()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Warned(new SendWarning(SendWarningKind.EmptySubject)) with { Revision = 7 });

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Dialogs.Shown.Count == 1);
        _harness.Dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));

        Assert.True(await send);
        SendFreezeRequest request = Assert.Single(_harness.Freezer.Freezes);
        Assert.Equal((SendingTest.Draft, 7L, SendAction.Send), (request.Draft, request.ExpectedRevision, request.Action));
    }

    [Fact]
    public async Task The_check_receives_the_user_text_and_unfilled_variables_from_the_editor()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        editor.ContentResult = new ComposeEditorContentResult(
            ComposeEditorStatus.Applied,
            new ComposeEditorContent(3, "{}", "<p>x</p>", "x\nSig", "See the attached file", 1));
        _harness.Freezer.Preparations.Add(SendingTest.Ready());

        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal((SendingTest.Draft, "See the attached file", 1), Assert.Single(_harness.Freezer.Prepares));
    }

    [Fact]
    public async Task While_attachments_are_being_added_the_compose_is_read_only_with_a_notice_and_then_sends()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready(pendingAttachments: true));
        _harness.Freezer.Preparations.Add(SendingTest.Ready(revision: 3));
        _harness.Freezer.WaitGate = new TaskCompletionSource<bool>();

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Freezer.Waits.Count == 1);

        Assert.Equal([true], editor.Locks);
        Assert.Equal("正在加入附件…", compose.Notice);
        _harness.Freezer.WaitGate.SetResult(true);
        Assert.True(await send);
        Assert.Null(compose.Notice);
        Assert.Equal(3L, Assert.Single(_harness.Freezer.Freezes).ExpectedRevision);
        Assert.Equal([true], editor.Locks);
    }

    [Fact]
    public async Task Attachments_still_being_added_after_twenty_seconds_unlock_the_compose_and_explain()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready(pendingAttachments: true));
        _harness.Freezer.WaitGate = new TaskCompletionSource<bool>();
        _harness.Freezer.WaitGate.SetResult(false);

        Assert.False(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal([true, false], editor.Locks);
        Assert.Equal("附件仍在加入，請稍後再寄送。", compose.Notice);
        Assert.Empty(_harness.Freezer.Freezes);
    }

    [Fact]
    public async Task An_attachment_that_failed_while_waiting_blocks_after_the_wait_without_asking_confirmed_warnings_again()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        var subject = new SendWarning(SendWarningKind.EmptySubject);
        _harness.Freezer.Preparations.Add(SendingTest.Warned(subject) with { HasPendingAttachments = true });
        _harness.Freezer.Preparations.Add(SendingTest.Warned(subject));

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Dialogs.Shown.Count == 1);
        _harness.Dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));

        Assert.True(await send);
        Assert.Single(_harness.Dialogs.Shown);
        Assert.Equal(2, _harness.Freezer.Prepares.Count);
    }

    [Fact]
    public async Task A_draft_changed_before_the_freeze_keeps_the_compose_open_and_explains_why()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        _harness.Freezer.FreezeResult = _ => new SendFreezeResult(SendFreezeStatus.DraftChanged);

        Assert.False(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal("草稿在寄送前被修改了，請確認內容後再寄送一次。", compose.Notice);
        Assert.Equal([true, false], editor.Locks);
        Assert.Null(_harness.Toasts.CurrentCountdown);
        Assert.False(compose.IsClosed);

        // 再寄送一次時清除上次的說明
        _harness.Freezer.FreezeResult = _ => new SendFreezeResult(SendFreezeStatus.Frozen, SendingTest.Submission);
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));
        Assert.Null(compose.Notice);
    }

    [Fact]
    public async Task A_frozen_send_shows_a_countdown_that_stays_until_the_submission_leaves_scheduled()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready(addresses: To("bob@example.org", "carol@example.net", "dave@example.com")));
        _harness.Reader.Entries[SendingTest.Submission] = SendingTest.Entry(SendingTest.Submission, SubmissionState.Scheduled);

        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal(TimeSpan.FromSeconds(5), Assert.Single(_harness.Freezer.Freezes).Countdown);
        Countdown countdown = Assert.IsType<Countdown>(_harness.Toasts.CurrentCountdown);
        Assert.Equal(("寄給 bob@example.org、carol@example.net 等 3 人", "5 秒後寄出", "立即寄送", "取消"), (countdown.Message, countdown.RemainingText, countdown.RunNowLabel, countdown.CancelLabel));

        _harness.Compose.Time.Advance(6);
        Assert.Same(countdown, _harness.Toasts.CurrentCountdown);
        Assert.Equal("0 秒後寄出", countdown.RemainingText);
        _harness.Reader.Set(SendingTest.Submission, SubmissionState.Scheduled);
        Assert.Same(countdown, _harness.Toasts.CurrentCountdown);

        _harness.Reader.Set(SendingTest.Submission, SubmissionState.Queued);
        await EventuallyAsync(() => _harness.Toasts.CurrentCountdown is null);
        Assert.Equal(CountdownOutcome.Closed, await countdown.Completion);
    }

    [Fact]
    public async Task The_countdown_length_follows_the_setting_and_zero_sends_without_a_countdown()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        SendingPreferences.WriteUndoSeconds(_harness.Settings, 0);

        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal(TimeSpan.Zero, Assert.Single(_harness.Freezer.Freezes).Countdown);
        Assert.Null(_harness.Toasts.CurrentCountdown);
        Assert.Equal("正在寄出", _harness.Toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Send_now_in_the_countdown_asks_the_service_to_send_now()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.True(_harness.Toasts.CurrentCountdown!.RunNow());

        await EventuallyAsync(() => _harness.Commands.SentNow.Count == 1);
        Assert.Equal(SendingTest.Submission, _harness.Commands.SentNow[0]);
        Assert.Empty(_harness.Commands.Returned);
    }

    [Fact]
    public async Task Cancel_in_the_countdown_returns_to_the_draft_and_reopens_it_when_the_service_succeeds()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.True(_harness.Toasts.CurrentCountdown!.Cancel());

        await EventuallyAsync(() => _harness.Launcher.Opened.Count == 1);
        Assert.Equal([SendingTest.Submission], _harness.Commands.Returned);
        Assert.Equal(SendingTest.Draft, _harness.Launcher.Opened[0]);
        Assert.Equal("已取消寄送，草稿已重新開啟", _harness.Toasts.CurrentToast?.Message);
        Assert.Equal(0, _harness.Coordinator.TrackedCount);
    }

    [Fact]
    public async Task Cancel_at_the_end_of_the_countdown_that_loses_to_the_schedule_says_sending_started_and_never_cancelled()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        _harness.Commands.ReturnResult = new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Submitting);
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));
        _harness.Compose.Time.Advance(5);

        Assert.True(_harness.Toasts.CurrentCountdown!.Cancel());

        await EventuallyAsync(() => _harness.Commands.Returned.Count == 1);
        await EventuallyAsync(() => _harness.Toasts.CurrentToast is not null);
        Assert.Equal("已經開始寄送，無法取消", _harness.Toasts.CurrentToast!.Message);
        Assert.Empty(_harness.Launcher.Opened);

        // 之後寄出時照常回報已寄出
        _harness.Reader.Set(SendingTest.Submission, SubmissionState.Accepted);
        await EventuallyAsync(() => _harness.Toasts.CurrentToast?.Message == "已寄出");
    }

    [Fact]
    public async Task Send_later_freezes_with_the_chosen_time_and_no_countdown()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.SendLater, Token);
        await EventuallyAsync(() => _harness.SendLater.Shown.Count == 1);
        (ComposeViewModel shownFor, SendLaterPickerViewModel picker) = _harness.SendLater.Shown[0];
        SendLaterOption tomorrow = picker.Options[1];
        picker.Choose(tomorrow);

        Assert.True(await send);
        Assert.Same(compose, shownFor);
        SendFreezeRequest request = Assert.Single(_harness.Freezer.Freezes);
        Assert.Equal((tomorrow.SendAt, TimeSpan.Zero), (request.SendAt, request.Countdown));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8)), tomorrow.SendAt);
        Assert.StartsWith("將於 ", _harness.Toasts.CurrentToast?.Message, StringComparison.Ordinal);
        Assert.Null(_harness.Toasts.CurrentCountdown);
    }

    [Fact]
    public async Task Cancelling_the_send_later_picker_keeps_the_draft_open()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());

        Task<bool> send = _harness.Coordinator.SendAsync(compose, ComposeSendAction.SendLater, Token);
        await EventuallyAsync(() => _harness.SendLater.Shown.Count == 1);
        _harness.SendLater.Shown[0].Picker.Cancel();

        Assert.False(await send);
        Assert.Empty(_harness.Freezer.Freezes);
        Assert.Empty(editor.Locks);
    }

    [Fact]
    public async Task Send_and_archive_is_frozen_as_the_send_action()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());

        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.SendAndArchive, Token));

        Assert.Equal(SendAction.SendAndArchive, Assert.Single(_harness.Freezer.Freezes).Action);
    }

    [Fact]
    public async Task A_second_send_while_the_first_is_still_checking_does_nothing()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Warned(new SendWarning(SendWarningKind.EmptySubject)));

        Task<bool> first = _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token);
        await EventuallyAsync(() => _harness.Dialogs.Shown.Count == 1);
        Assert.False(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));
        _harness.Dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        Assert.False(await first);
        Assert.Single(_harness.Freezer.Prepares);
    }

    [Fact]
    public async Task A_sent_message_is_reported_once_and_no_longer_tracked()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        _harness.Reader.Set(SendingTest.Submission, SubmissionState.Accepted);

        await EventuallyAsync(() => _harness.Toasts.CurrentToast?.Message == "已寄出");
        Assert.Null(_harness.Toasts.CurrentCountdown);
        Assert.Equal(0, _harness.Coordinator.TrackedCount);
    }

    [Fact]
    public async Task A_submission_that_needs_attention_is_reported_and_counted_until_it_leaves_that_state()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        _harness.Reader.Set(SendingTest.Submission, SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected);

        await EventuallyAsync(() => _harness.Attention.Count == 1);
        Assert.Equal("無法寄出：伺服器拒絕了收件者", _harness.Toasts.CurrentToast?.Message);
        _harness.Reader.Remove(SendingTest.Submission);
        await EventuallyAsync(() => _harness.Attention.Count == 0);
        Assert.Equal(0, _harness.Coordinator.TrackedCount);
    }

    [Fact]
    public async Task An_unknown_outcome_is_reported_and_counted()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();
        _harness.Freezer.Preparations.Add(SendingTest.Ready());
        Assert.True(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        _harness.Reader.Set(SendingTest.Submission, SubmissionState.OutcomeUnknown);

        await EventuallyAsync(() => _harness.Attention.Count == 1);
        Assert.Equal("不確定是否已寄出", _harness.Toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task A_draft_that_can_no_longer_be_sent_explains_why()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync();

        Assert.False(await _harness.Coordinator.SendAsync(compose, ComposeSendAction.Send, Token));

        Assert.Equal("這份草稿已經寄出或捨棄，無法再寄送。", compose.Notice);
    }
}
