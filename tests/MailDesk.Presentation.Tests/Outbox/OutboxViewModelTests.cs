using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Outbox.OutboxTest;

namespace MailDesk.Presentation.Tests.Outbox;

public sealed class OutboxViewModelTests : IDisposable
{
    private readonly OutboxHarness _harness = new();

    private OutboxViewModel Outbox => _harness.Outbox;

    public void Dispose() => _harness.Dispose();

    // ── 每個狀態的可用動作 ──

    private static readonly SubmissionAction[] General = [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard];

    private static readonly Dictionary<string, (OutboxEntry Entry, SubmissionAction[] Expected)> ActionCases = new()
    {
        ["scheduled countdown"] = (Entry(1, SubmissionState.Scheduled, schedule: Countdown(5)), [SubmissionAction.SendNow, SubmissionAction.ReturnToDraft]),
        ["scheduled send later"] = (Entry(1, SubmissionState.Scheduled, schedule: Delayed()), [SubmissionAction.SendNow, SubmissionAction.Reschedule, SubmissionAction.ReturnToDraft]),
        ["queued"] = (Entry(1, SubmissionState.Queued), [SubmissionAction.ReturnToDraft]),
        ["submitting"] = (Entry(1, SubmissionState.Submitting), []),
        ["outcome unknown"] = (Entry(1, SubmissionState.OutcomeUnknown), [SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft]),
        ["sender deleted"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.SenderDeleted), [SubmissionAction.ReturnToDraft]),
        ["schedule missed"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed, Delayed()), [SubmissionAction.SendNow, SubmissionAction.ReturnToDraft]),
        ["account disabled"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.AccountDisabled), General),
        ["settings changed"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.OutgoingSettingsChanged), General),
        ["recipients rejected"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected), General),
        ["too large"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.MessageTooLarge), General),
        ["sender rejected"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.SenderRejected), General),
        ["authentication disabled"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.AuthenticationMethodDisabled), General),
        ["certificate"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.CertificateUntrusted), General),
        ["server rejected"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.ServerRejected), General),
        ["too many failures"] = (Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.TooManyTemporaryFailures), General),
        ["accepted, copy not needed"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.NotNeeded, policy: SentCopyPolicy.ServerSaves), []),
        ["accepted, copy pending"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.Pending), []),
        ["accepted, copy checking"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.Checking), []),
        ["accepted, copy appending"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.Appending), []),
        ["accepted, copy outcome unknown"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.OutcomeUnknown), []),
        ["accepted, copy done"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.Done), []),
        ["accepted, copy failed"] = (Entry(1, SubmissionState.Accepted, copy: SentCopyState.Failed), [SubmissionAction.RetryCopy]),
    };

    public static TheoryData<string> ActionCaseNames => [.. ActionCases.Keys];

    [Theory]
    [MemberData(nameof(ActionCaseNames))]
    public async Task The_detail_offers_exactly_the_actions_allowed_in_each_state(string state)
    {
        (OutboxEntry entry, SubmissionAction[] expected) = ActionCases[state];
        await _harness.StartAsync(entry);

        OutboxDetailViewModel detail = _harness.Select(1);

        Assert.Equal(expected, detail.Actions.Select(action => action.Action));
    }

    [Fact]
    public async Task No_state_offers_a_send_again_for_everything()
    {
        await _harness.StartAsync(
            Entry(1, SubmissionState.Queued),
            Entry(2, SubmissionState.Submitting),
            Entry(3, SubmissionState.Accepted, copy: SentCopyState.Done));

        foreach (OutboxRowViewModel row in Outbox.Rows)
        {
            Outbox.SelectedRow = row;
            Assert.DoesNotContain(Outbox.Detail!.Actions, action => action.Action == SubmissionAction.Resend);
        }
    }

    // ── 狀態文字 ──

    [Fact]
    public async Task The_countdown_shows_the_remaining_seconds_and_updates_every_second()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Countdown(5)));
        OutboxDetailViewModel detail = _harness.Select(1);

        Assert.Equal("5 秒後寄出", Outbox.Rows[0].Status);
        _harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("3 秒後寄出", Outbox.Rows[0].Status);
        Assert.Equal("3 秒後寄出", detail.SubmissionState);

        // 時間到了也只顯示 0 秒，狀態由讀取到的寄送決定
        _harness.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("0 秒後寄出", Outbox.Rows[0].Status);
    }

    [Fact]
    public async Task The_countdown_timer_stops_when_no_row_is_counting_down()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Countdown(5)));
        int withCountdown = _harness.Clock.ActiveTimers;

        _harness.Reader.Set(Entry(1, SubmissionState.Queued));

        Assert.Equal(withCountdown - 1, _harness.Clock.ActiveTimers);
    }

    [Fact]
    public async Task A_send_later_row_shows_the_scheduled_time_as_both_its_status_and_its_time()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Delayed()));

        string time = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8)).ToString("g", CultureInfo.CurrentCulture);
        Assert.Equal("將於 " + time + " 寄出", Outbox.Rows[0].Status);
        Assert.Equal(time, Outbox.Rows[0].Time);
    }

    [Fact]
    public async Task A_queued_message_waits_for_a_connection_while_its_account_is_offline()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));
        Assert.Equal("等待寄出", Outbox.Rows[0].Status);

        _harness.SyncService.Publish(Work, AccountSyncState.Offline);
        Assert.Equal("等待連線", Outbox.Rows[0].Status);

        _harness.SyncService.Publish(Work, AccountSyncState.Synced);
        Assert.Equal("等待寄出", Outbox.Rows[0].Status);
    }

    [Theory]
    [InlineData(SubmissionState.Submitting, null, SentCopyState.NotStarted, "寄送中")]
    [InlineData(SubmissionState.OutcomeUnknown, null, SentCopyState.NotStarted, "不確定是否已寄出")]
    [InlineData(SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected, SentCopyState.NotStarted, "無法寄出：伺服器拒絕了收件者")]
    [InlineData(SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed, SentCopyState.NotStarted, "無法寄出：排程的時間已過")]
    [InlineData(SubmissionState.Accepted, null, SentCopyState.Done, "已寄出（寄件副本：已保存）")]
    [InlineData(SubmissionState.Accepted, null, SentCopyState.NotNeeded, "已寄出（寄件副本：已保存）")]
    [InlineData(SubmissionState.Accepted, null, SentCopyState.Appending, "已寄出（寄件副本：保存中）")]
    [InlineData(SubmissionState.Accepted, null, SentCopyState.Failed, "已寄出（寄件副本：無法保存）")]
    public async Task Each_state_has_its_own_status_text(SubmissionState state, SubmissionAttentionReason? reason, SentCopyState copy, string expected)
    {
        await _harness.StartAsync(Entry(1, state, reason, copy: copy));

        Assert.Equal(expected, Outbox.Rows[0].Status);
    }

    [Fact]
    public async Task Each_row_shows_the_recipients_subject_account_status_and_time()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued, account: Personal, subject: string.Empty));

        OutboxRowViewModel row = Outbox.Rows[0];
        Assert.Equal("Bob", row.Recipients);
        Assert.Equal("（沒有主旨）", row.Subject);
        Assert.Equal("個人信箱", row.Account);
        Assert.Equal(FixedTimeProvider.Thursday.AddMinutes(-10).ToString("t", CultureInfo.CurrentCulture), row.Time);
        Assert.Contains("等待寄出", row.AutomationName, StringComparison.Ordinal);
    }

    // ── 分組與即時更新 ──

    [Fact]
    public async Task Rows_are_grouped_into_waiting_needs_attention_and_done_in_that_order()
    {
        await _harness.StartAsync(
            Entry(1, SubmissionState.Accepted, copy: SentCopyState.Done),
            Entry(2, SubmissionState.OutcomeUnknown),
            Entry(3, SubmissionState.Queued),
            Entry(4, SubmissionState.Accepted, copy: SentCopyState.Failed),
            Entry(5, SubmissionState.Scheduled, schedule: Countdown(5)),
            Entry(6, SubmissionState.NeedsAttention, SubmissionAttentionReason.MessageTooLarge),
            Entry(7, SubmissionState.Submitting));

        Assert.Equal([3L, 5, 7, 2, 4, 6, 1], Outbox.Rows.Select(row => row.Id.Value));
        Assert.Equal(
            [OutboxGroup.Waiting, OutboxGroup.Waiting, OutboxGroup.Waiting, OutboxGroup.Attention, OutboxGroup.Attention, OutboxGroup.Attention, OutboxGroup.Done],
            Outbox.Rows.Select(row => row.Group));
        Assert.Equal(["等待", "需要處理", "完成"], Outbox.Rows.Select(row => row.GroupTitle).Distinct());
    }

    [Fact]
    public async Task A_change_in_the_reader_moves_the_row_to_its_new_group_and_keeps_it_selected()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued), Entry(2, SubmissionState.Queued));
        OutboxRowViewModel row = Outbox.Rows[0];
        _harness.Select(1);

        _harness.Reader.Set(Entry(1, SubmissionState.OutcomeUnknown), Entry(2, SubmissionState.Queued));

        Assert.Equal([2L, 1], Outbox.Rows.Select(item => item.Id.Value));
        Assert.Same(row, Outbox.Rows[1]);
        Assert.Same(row, Outbox.SelectedRow);
        Assert.Equal(OutboxGroup.Attention, row.Group);
        Assert.Equal("不確定是否已寄出", Outbox.Detail!.SubmissionState);
        Assert.Equal(4, Outbox.Detail.Actions.Count);
    }

    [Fact]
    public async Task A_row_that_changes_group_alone_is_added_again_so_the_grouping_follows()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Submitting));
        int resets = 0;
        Outbox.Rows.CollectionChanged += (_, _) => resets++;

        _harness.Reader.Set(Entry(1, SubmissionState.OutcomeUnknown));

        Assert.True(resets > 0);
        Assert.Equal(OutboxGroup.Attention, Outbox.Rows[0].Group);
    }

    [Fact]
    public async Task The_list_clearing_the_selection_while_rows_are_rearranged_does_not_lose_the_selection()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued), Entry(2, SubmissionState.Queued));
        _harness.Select(2);

        // 清單控制項在集合重設時把選取設為空
        Outbox.Rows.CollectionChanged += (_, _) => Outbox.SelectedRow = null;
        var notified = new List<string?>();
        Outbox.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        _harness.Reader.Set(Entry(2, SubmissionState.Queued), Entry(1, SubmissionState.Queued));

        Assert.Equal(2, Outbox.SelectedRow?.Id.Value);
        Assert.Contains(nameof(OutboxViewModel.SelectedRow), notified);
    }

    [Fact]
    public async Task A_selected_message_that_leaves_the_outbox_clears_the_detail()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));
        _harness.Select(1);

        _harness.Reader.Set();

        Assert.Null(Outbox.SelectedRow);
        Assert.Null(Outbox.Detail);
        Assert.False(Outbox.HasEntries);
    }

    [Fact]
    public async Task The_fixed_item_appears_only_while_there_are_messages_in_the_outbox()
    {
        await _harness.StartAsync();
        Assert.False(Outbox.HasEntries);

        _harness.Reader.Set(Entry(1, SubmissionState.Queued));
        Assert.True(Outbox.HasEntries);

        _harness.Reader.Set();
        Assert.False(Outbox.HasEntries);
    }

    [Fact]
    public async Task Notifications_that_arrive_during_a_read_are_merged_into_one_more_read()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));
        int before = _harness.Reader.Lists;
        var gate = new TaskCompletionSource();
        _harness.Reader.Gate = gate;

        _harness.Reader.Set(Entry(1, SubmissionState.Submitting));
        _harness.Reader.Set(Entry(1, SubmissionState.Accepted, copy: SentCopyState.Pending));
        _harness.Reader.Set(Entry(1, SubmissionState.Accepted, copy: SentCopyState.Done));
        _harness.Reader.Gate = null;
        gate.SetResult();
        await Outbox.CurrentLoad;

        Assert.Equal(before + 2, _harness.Reader.Lists);
        Assert.Equal("已寄出（寄件副本：已保存）", Outbox.Rows[0].Status);
    }

    // ── 徽章與需要處理 ──

    [Fact]
    public async Task The_badge_counts_the_rows_that_need_attention()
    {
        await _harness.StartAsync(
            Entry(1, SubmissionState.OutcomeUnknown),
            Entry(2, SubmissionState.NeedsAttention, SubmissionAttentionReason.SenderRejected),
            Entry(3, SubmissionState.Accepted, copy: SentCopyState.Failed),
            Entry(4, SubmissionState.Queued),
            Entry(5, SubmissionState.Accepted, copy: SentCopyState.Done));

        Assert.Equal(3, Outbox.AttentionCount);
        Assert.Equal("待寄匣，3 封需要處理", Outbox.NavigationName);
        Assert.Equal(3, _harness.Attention.Count);

        _harness.Reader.Set(Entry(1, SubmissionState.Accepted, copy: SentCopyState.Pending), Entry(4, SubmissionState.Queued));
        Assert.Equal(0, Outbox.AttentionCount);
        Assert.Equal("待寄匣", Outbox.NavigationName);
        Assert.Equal(0, _harness.Attention.Count);
    }

    [Fact]
    public async Task A_message_also_reported_by_the_send_notice_counts_once()
    {
        _harness.Attention.Add(SendCoordinator.AttentionSource, SendCoordinator.AttentionItem(new SubmissionId(1)));

        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        Assert.Equal(1, _harness.Attention.Count);
    }

    [Fact]
    public async Task The_attention_item_opens_the_outbox_selects_its_row_and_moves_focus_to_the_list()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued), Entry(2, SubmissionState.OutcomeUnknown));
        FocusTarget? requested = null;
        _harness.Workspace.Focus.FocusRequested += (_, target) => requested = target;

        Assert.True(_harness.Attention.ShowOldest());

        Assert.True(_harness.Workspace.IsOutboxShown);
        Assert.Equal(2, Outbox.SelectedRow?.Id.Value);
        Assert.Equal(FocusRegion.List, requested?.Region);
    }

    [Fact]
    public async Task Disposing_removes_the_attention_items()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        Outbox.Dispose();

        Assert.Equal(0, _harness.Attention.Count);
    }

    // ── 重複寄送的確認 ──

    [Fact]
    public async Task Cancelling_the_send_again_confirmation_does_not_call_the_service()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Resend);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_harness.Dialogs.Shown);
        Assert.Equal("重新寄送", dialog.PrimaryText);
        Assert.Contains("兩封", dialog.Message, StringComparison.Ordinal);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        result.SetResult(ConfirmationResult.Cancelled);
        await run;

        Assert.Empty(_harness.Commands.Calls);
    }

    [Fact]
    public async Task Confirming_send_again_resends_and_reports_the_result()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Resend);
        _harness.Dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;

        Assert.Equal(["Resend 1"], _harness.Commands.Calls);
        Assert.Equal("已重新排入寄送", _harness.Toast);
    }

    [Fact]
    public async Task Sending_a_restored_message_now_first_warns_that_the_original_profile_may_have_sent_it()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored));

        Task cancelled = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.SendNow);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> result) = Assert.Single(_harness.Dialogs.Shown);
        Assert.Equal("立即寄送", dialog.PrimaryText);
        Assert.Contains("原來的設定檔", dialog.Message, StringComparison.Ordinal);
        result.SetResult(ConfirmationResult.Cancelled);
        await cancelled;
        Assert.Empty(_harness.Commands.Calls);

        Task confirmed = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.SendNow);
        _harness.Dialogs.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await confirmed;

        Assert.Equal(["SendNow 1"], _harness.Commands.Calls);
        Assert.Equal("已排入寄送", _harness.Toast);
    }

    [Fact]
    public async Task Sending_a_scheduled_message_now_does_not_ask_for_confirmation()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Delayed()));

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.SendNow);

        Assert.Empty(_harness.Dialogs.Shown);
        Assert.Equal(["SendNow 1"], _harness.Commands.Calls);
    }

    [Fact]
    public async Task Returning_an_outcome_unknown_message_to_a_draft_warns_about_sending_twice_first()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[0].Dialog;
        Assert.Equal("返回草稿", dialog.PrimaryText);
        Assert.Contains("兩封", dialog.Message, StringComparison.Ordinal);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await run;
        Assert.Empty(_harness.Commands.Calls);

        run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);
        _harness.Dialogs.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;
        Assert.Equal(["ReturnToDraft 1"], _harness.Commands.Calls);
        Assert.Equal([new Core.Compose.DraftId(1)], _harness.Launcher.Opened);
        Assert.Equal("已返回草稿", _harness.Toast);
    }

    [Fact]
    public async Task Returning_a_queued_message_to_a_draft_needs_no_confirmation_and_opens_the_draft()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);

        Assert.Empty(_harness.Dialogs.Shown);
        Assert.Equal(["ReturnToDraft 1"], _harness.Commands.Calls);
        Assert.Equal([new Core.Compose.DraftId(1)], _harness.Launcher.Opened);
    }

    [Fact]
    public async Task Discarding_asks_first_and_then_discards_the_message_and_its_draft()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.MessageTooLarge));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Discard);
        Assert.Equal("捨棄郵件", _harness.Dialogs.Shown[0].Dialog.PrimaryText);
        Assert.Equal(ConfirmationChoice.Cancel, _harness.Dialogs.Shown[0].Dialog.DefaultChoice);
        _harness.Dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;

        Assert.Equal(["Discard 1"], _harness.Commands.Calls);
        Assert.Equal(["discard 1"], _harness.Drafts.Calls);
        Assert.Equal("已捨棄這封郵件", _harness.Toast);
    }

    [Fact]
    public async Task Cancelling_the_discard_confirmation_keeps_the_message()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.MessageTooLarge));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Discard);
        _harness.Dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await run;

        Assert.Empty(_harness.Commands.Calls);
        Assert.Empty(_harness.Drafts.Calls);
    }

    [Theory]
    [InlineData(SubmissionAttentionReason.AccountDisabled)]
    [InlineData(SubmissionAttentionReason.OutgoingSettingsChanged)]
    public async Task Retrying_after_a_settings_check_failed_confirms_the_current_settings_first(SubmissionAttentionReason reason)
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, reason));

        Task run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Retry);
        Assert.Equal("以目前的設定重試", _harness.Dialogs.Shown[0].Dialog.PrimaryText);
        _harness.Dialogs.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await run;
        Assert.Empty(_harness.Commands.Calls);

        run = Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Retry);
        _harness.Dialogs.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await run;
        Assert.Equal(["Retry 1"], _harness.Commands.Calls);
    }

    [Fact]
    public async Task Retrying_after_a_server_rejection_needs_no_confirmation()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected));

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Retry);

        Assert.Empty(_harness.Dialogs.Shown);
        Assert.Equal(["Retry 1"], _harness.Commands.Calls);
        Assert.Equal("已重新排入寄送", _harness.Toast);
    }

    // ── 其他動作 ──

    [Theory]
    [InlineData(SubmissionAction.SendNow, "SendNow 1", "已排入寄送")]
    [InlineData(SubmissionAction.ConfirmSent, "ConfirmSent 1", "已標示為已寄出")]
    [InlineData(SubmissionAction.Reconcile, "Reconcile 1", "帳號連線時會核對寄件備份")]
    [InlineData(SubmissionAction.RetryCopy, "RetryCopy 1", "帳號連線時會重新保存寄件副本")]
    public async Task Each_action_calls_its_service_and_shows_the_result(SubmissionAction action, string call, string toast)
    {
        OutboxEntry entry = action switch
        {
            SubmissionAction.SendNow => Entry(1, SubmissionState.Scheduled, schedule: Countdown(5)),
            SubmissionAction.RetryCopy => Entry(1, SubmissionState.Accepted, copy: SentCopyState.Failed),
            _ => Entry(1, SubmissionState.OutcomeUnknown),
        };
        await _harness.StartAsync(entry);

        await Outbox.ExecuteAsync(new SubmissionId(1), action);

        Assert.Equal([call], _harness.Commands.Calls);
        Assert.Equal(toast, _harness.Toast);
    }

    [Fact]
    public async Task Changing_the_time_reschedules_to_the_chosen_time()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Delayed()));
        _harness.SendTime.OnShow = picker => picker.Choose(picker.Options[1]);

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Reschedule);

        SendLaterPickerViewModel shown = Assert.Single(_harness.SendTime.Shown);
        Assert.Equal(["Reschedule 1"], _harness.Commands.Calls);
        Assert.Equal([shown.Options[1].SendAt], _harness.Commands.Rescheduled);
        Assert.StartsWith("將於 ", _harness.Toast, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_the_time_picker_does_not_reschedule()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Delayed()));
        _harness.SendTime.OnShow = picker => picker.Cancel();

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.Reschedule);

        Assert.Empty(_harness.Commands.Calls);
    }

    [Fact]
    public async Task Clicking_an_action_button_runs_the_action_for_its_message()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued), Entry(2, SubmissionState.Scheduled, schedule: Countdown(5)));
        OutboxDetailViewModel detail = _harness.Select(2);

        await detail.Actions.Single(action => action.Action == SubmissionAction.SendNow).Command.ExecuteAsync(null);

        Assert.Equal(["SendNow 2"], _harness.Commands.Calls);
    }

    // ── 不允許時的說明 ──

    [Fact]
    public async Task When_sending_already_started_the_refusal_says_so()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Scheduled, schedule: Countdown(5)));
        _harness.Commands.Results["ReturnToDraft"] = new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Submitting);

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);

        Assert.Equal("已經開始寄送，無法「返回草稿」", _harness.Toast);
        Assert.Empty(_harness.Launcher.Opened);
    }

    [Fact]
    public async Task A_refused_action_explains_the_current_state()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));
        _harness.Commands.Results["ConfirmSent"] = new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Accepted);

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ConfirmSent);

        Assert.Equal("無法「確認已寄出」：這封郵件目前是「已寄出」", _harness.Toast);
    }

    [Fact]
    public async Task A_message_that_no_longer_exists_says_it_left_the_outbox()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));
        _harness.Commands.Results["ReturnToDraft"] = new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null);

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);

        Assert.Equal("這封郵件已不在待寄匣", _harness.Toast);
    }

    [Fact]
    public async Task An_action_the_current_state_does_not_allow_is_explained_without_calling_the_service()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Submitting));

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);

        Assert.Empty(_harness.Commands.Calls);
        Assert.Equal("已經開始寄送，無法「返回草稿」", _harness.Toast);
    }

    [Fact]
    public async Task An_unexpected_failure_is_reported_and_explained()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));
        _harness.Launcher.Failure = new InvalidOperationException("boom");

        await Outbox.ExecuteAsync(new SubmissionId(1), SubmissionAction.ReturnToDraft);

        Assert.Single(_harness.Failures);
        Assert.Equal("無法完成這個動作，請稍後再試", _harness.Toast);
    }

    // ── 詳細區 ──

    [Fact]
    public async Task The_detail_shows_the_submission_and_the_sent_copy_on_separate_lines()
    {
        OutboxEntry entry = Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected) with
        {
            LastError = new SubmissionError("Policy", "RcptTo", "550 5.1.1"),
            RejectedRecipients = [new RejectedRecipient("nobody@example.org", "550 5.1.1", "User unknown")],
            ServerResponse = "550 5.1.1 User unknown",
        };
        await _harness.StartAsync(entry);

        OutboxDetailViewModel detail = _harness.Select(1);

        Assert.Equal("Agenda", detail.Subject);
        Assert.Equal("收件者：Bob <bob@example.org>", detail.Recipients);
        Assert.Equal("帳號：青嶼科技", detail.Account);
        Assert.Equal("無法寄出：伺服器拒絕了收件者", detail.SubmissionState);
        Assert.Equal(
            ["最後的錯誤：伺服器拒絕了收件者（550 5.1.1）", "被拒的收件者：", "nobody@example.org：550 5.1.1 User unknown", "伺服器的回應：550 5.1.1 User unknown"],
            detail.SubmissionLines);
        Assert.Equal(string.Join(Environment.NewLine, detail.SubmissionLines), detail.SubmissionDetails);
        Assert.Equal("寄出之後才會保存", detail.CopyState);
        Assert.Empty(detail.CopyLines);
        Assert.Empty(detail.CopyDetails);
    }

    [Fact]
    public async Task A_failed_sent_copy_explains_the_error_and_that_retrying_does_not_resend()
    {
        OutboxEntry entry = Entry(1, SubmissionState.Accepted, copy: SentCopyState.Failed) with
        {
            Copy = new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.Failed, new SubmissionError(null, "NoSentFolder", null)),
        };
        await _harness.StartAsync(entry);

        OutboxDetailViewModel detail = _harness.Select(1);

        Assert.Equal("無法保存到寄件備份", detail.CopyState);
        Assert.Equal(["最後的錯誤：帳號沒有寄件備份資料夾", "重試副本只會再保存一次，不會重新寄送郵件。"], detail.CopyLines);
    }

    [Fact]
    public async Task An_outcome_unknown_message_shows_the_progress_of_the_check()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown));
        OutboxDetailViewModel detail = _harness.Select(1);
        Assert.Single(detail.SubmissionLines);

        _harness.Reader.Set(Entry(1, SubmissionState.OutcomeUnknown) with { Reconciliation = new SubmissionReconciliation(ReconciliationState.Requested, null) });
        Assert.Equal("已要求核對：帳號連線時會在寄件備份中尋找這封郵件。", detail.SubmissionLines[1]);

        DateTimeOffset checkedAt = FixedTimeProvider.Thursday.AddMinutes(-1);
        _harness.Reader.Set(Entry(1, SubmissionState.OutcomeUnknown) with { Reconciliation = new SubmissionReconciliation(ReconciliationState.NotFound, checkedAt) });
        Assert.Same(detail, Outbox.Detail);
        Assert.Equal("寄件備份中找不到這封郵件；伺服器仍可能已經寄出。", detail.SubmissionLines[1]);
        Assert.Equal("核對時間：" + checkedAt.ToString("g", CultureInfo.CurrentCulture), detail.SubmissionLines[2]);
    }

    [Fact]
    public async Task A_missed_schedule_whose_time_was_cleaned_up_is_still_explained()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed, schedule: null));

        OutboxDetailViewModel detail = _harness.Select(1);

        Assert.Equal(["預定的寄送時間已過，不會自動補寄。"], detail.SubmissionLines);
    }

    [Fact]
    public async Task The_action_buttons_are_kept_when_another_message_changes()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.OutcomeUnknown), Entry(2, SubmissionState.Queued));
        OutboxDetailViewModel detail = _harness.Select(1);
        OutboxActionViewModel first = detail.Actions[0];

        _harness.Reader.Set(Entry(1, SubmissionState.OutcomeUnknown), Entry(2, SubmissionState.Submitting));

        Assert.Same(detail, Outbox.Detail);
        Assert.Same(first, detail.Actions[0]);
    }

    [Fact]
    public async Task An_account_with_sending_paused_is_explained_in_a_notice()
    {
        _harness.Reader.Paused.Add(Work);
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));

        Assert.Equal("「青嶼科技」的寄件已暫停，等待寄出的郵件不會送出。", Outbox.PausedNotice);
        Assert.Contains("這個帳號的寄件已暫停。", _harness.Select(1).SubmissionLines);

        _harness.Reader.Paused.Clear();
        _harness.Reader.Set(Entry(1, SubmissionState.Queued));
        Assert.Null(Outbox.PausedNotice);
    }

    [Fact]
    public async Task A_renamed_account_is_shown_with_its_new_name()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));

        _harness.Directory.Change(Mail.Directory(new Account(Work, "研發部", "me@example.com", 1)));

        Assert.Equal("研發部", Outbox.Rows[0].Account);
    }

    // ── 工作區 ──

    [Fact]
    public async Task Opening_the_outbox_shows_it_in_the_workspace_and_marks_the_fixed_item_current()
    {
        await _harness.StartAsync(Entry(1, SubmissionState.Queued));

        Outbox.Open();

        Assert.True(_harness.Workspace.IsOutboxShown);
        Assert.True(Outbox.IsCurrent);

        _harness.Workspace.NavigateTo(_harness.Workspace.CurrentView);
        Assert.False(Outbox.IsCurrent);
    }
}
