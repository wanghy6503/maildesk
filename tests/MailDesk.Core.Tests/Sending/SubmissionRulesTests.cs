using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;

namespace MailDesk.Core.Tests.Sending;

/// <summary>
/// 提交狀態機的純邏輯：每個狀態（含需要處理的每個原因、倒數與延後寄送、嘗試次數的邊界）乘以每個事件，
/// 合法的得到狀態表的結果，不合法的被拒絕並帶回目前的狀態；以及重試的間隔與待寄匣的合法動作。
/// </summary>
public sealed class SubmissionRulesTests
{
    private static readonly SubmissionAttentionReason[] PreflightReasons =
    [
        SubmissionAttentionReason.SenderDeleted,
        SubmissionAttentionReason.AccountDisabled,
        SubmissionAttentionReason.OutgoingSettingsChanged,
    ];

    private static readonly SubmissionAttentionReason[] ServerRejections =
    [
        SubmissionAttentionReason.RecipientsRejected,
        SubmissionAttentionReason.MessageTooLarge,
        SubmissionAttentionReason.SenderRejected,
        SubmissionAttentionReason.AuthenticationMethodDisabled,
        SubmissionAttentionReason.CertificateUntrusted,
        SubmissionAttentionReason.ServerRejected,
    ];

    /// <summary>每一種要分開判斷的事實：狀態，加上倒數或延後、嘗試次數在上限前後、需要處理的每個原因。</summary>
    private static readonly (string Name, SubmissionFacts Facts)[] Variants =
    [
        ("Scheduled/countdown", new SubmissionFacts(SubmissionState.Scheduled)),
        ("Scheduled/delayed", new SubmissionFacts(SubmissionState.Scheduled, IsDelayed: true)),
        ("Queued", new SubmissionFacts(SubmissionState.Queued)),
        ("Submitting/0", new SubmissionFacts(SubmissionState.Submitting)),
        ("Submitting/4", new SubmissionFacts(SubmissionState.Submitting, Attempts: 4)),
        ("OutcomeUnknown", new SubmissionFacts(SubmissionState.OutcomeUnknown)),
        .. Enum.GetValues<SubmissionAttentionReason>().Select(reason =>
            ($"NeedsAttention/{reason}", new SubmissionFacts(SubmissionState.NeedsAttention, reason))),
        ("Accepted", new SubmissionFacts(SubmissionState.Accepted)),
    ];

    /// <summary>
    /// 提交狀態表中所有合法的轉換；不在這裡的組合一律不允許。值的新狀態為 <see langword="null"/> 表示寄送被刪除（返回草稿、捨棄）。
    /// </summary>
    private static readonly Dictionary<(string Variant, SubmissionEvent Event, SubmissionAttentionReason? Reason), (SubmissionState? Next, SubmissionAttentionReason? Reason)> Allowed = BuildAllowed();

    public static TheoryData<int, int> RetryDelayRows => new()
    {
        { 1, 1 },
        { 2, 5 },
        { 3, 15 },
        { 4, 60 },
    };

    public static TheoryData<string, SubmissionAction[]> ActionRows => new()
    {
        { "Scheduled/countdown", [SubmissionAction.SendNow, SubmissionAction.ReturnToDraft] },
        { "Scheduled/delayed", [SubmissionAction.SendNow, SubmissionAction.Reschedule, SubmissionAction.ReturnToDraft] },
        { "Queued", [SubmissionAction.ReturnToDraft] },
        { "Submitting/0", [] },
        { "OutcomeUnknown", [SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft] },
        { "NeedsAttention/SenderDeleted", [SubmissionAction.ReturnToDraft] },
        { "NeedsAttention/ScheduleMissed", [SubmissionAction.SendNow, SubmissionAction.ReturnToDraft] },
        { "NeedsAttention/AccountDisabled", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/OutgoingSettingsChanged", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/RecipientsRejected", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/MessageTooLarge", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/SenderRejected", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/AuthenticationMethodDisabled", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/CertificateUntrusted", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/ServerRejected", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/TooManyTemporaryFailures", [SubmissionAction.Retry, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "NeedsAttention/Restored", [SubmissionAction.SendNow, SubmissionAction.Reschedule, SubmissionAction.ReturnToDraft, SubmissionAction.Discard] },
        { "Accepted", [] },
    };

    [Fact]
    public void Every_state_and_event_gets_the_result_of_the_state_table_and_anything_else_is_rejected_with_the_current_state()
    {
        var mismatches = new List<string>();
        int allowed = 0;
        foreach ((string name, SubmissionFacts facts) in Variants)
        {
            foreach (SubmissionEvent submissionEvent in Enum.GetValues<SubmissionEvent>())
            {
                foreach (SubmissionAttentionReason? reason in ReasonsFor(submissionEvent))
                {
                    SubmissionTransition actual = SubmissionRules.Decide(facts, submissionEvent, reason);
                    string combination = $"{name} + {submissionEvent}{(reason is null ? string.Empty : $"({reason})")}";
                    if (Allowed.TryGetValue((name, submissionEvent, reason), out (SubmissionState? Next, SubmissionAttentionReason? Reason) expected))
                    {
                        allowed++;
                        if (!actual.IsAllowed || actual.Next != expected.Next || actual.AttentionReason != expected.Reason || actual.Current != facts.State)
                        {
                            mismatches.Add($"{combination}: expected {Describe(expected.Next, expected.Reason)}, got {Describe(actual)}");
                        }
                    }
                    else if (actual.IsAllowed || actual.Current != facts.State || actual.Next is not null || actual.AttentionReason is not null)
                    {
                        mismatches.Add($"{combination}: expected rejected in {facts.State}, got {Describe(actual)}");
                    }
                }
            }
        }

        Assert.Empty(mismatches);
        Assert.Equal(Allowed.Count, allowed);
    }

    [Fact]
    public void A_rejected_event_reports_the_current_state()
    {
        SubmissionTransition transition = SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Submitting), SubmissionEvent.ReturnToDraft);

        Assert.False(transition.IsAllowed);
        Assert.False(transition.DeletesSubmission);
        Assert.Equal(SubmissionState.Submitting, transition.Current);
        Assert.Null(transition.Next);
    }

    [Fact]
    public void Returning_to_the_draft_and_discarding_delete_the_submission()
    {
        Assert.True(SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Queued), SubmissionEvent.ReturnToDraft).DeletesSubmission);
        Assert.True(SubmissionRules.Decide(
            new SubmissionFacts(SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected),
            SubmissionEvent.Discard).DeletesSubmission);
        Assert.False(SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Scheduled), SubmissionEvent.SendNow).DeletesSubmission);
    }

    [Theory]
    [MemberData(nameof(RetryDelayRows))]
    public void Temporary_failures_are_retried_after_one_five_fifteen_and_sixty_minutes(int failedAttempts, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), SubmissionRules.RetryDelay(failedAttempts));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void There_is_no_retry_delay_before_the_first_failure_or_after_the_last_attempt(int failedAttempts)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SubmissionRules.RetryDelay(failedAttempts));
    }

    [Theory]
    [InlineData(0, SubmissionState.Queued)]
    [InlineData(1, SubmissionState.Queued)]
    [InlineData(2, SubmissionState.Queued)]
    [InlineData(3, SubmissionState.Queued)]
    [InlineData(4, SubmissionState.NeedsAttention)]
    public void The_fifth_temporary_failure_needs_attention_instead_of_another_retry(int previousFailures, SubmissionState next)
    {
        SubmissionTransition transition = SubmissionRules.Decide(
            new SubmissionFacts(SubmissionState.Submitting, Attempts: previousFailures),
            SubmissionEvent.RetryableFailure);

        Assert.Equal(next, transition.Next);
        Assert.Equal(next == SubmissionState.NeedsAttention ? SubmissionAttentionReason.TooManyTemporaryFailures : null, transition.AttentionReason);
        Assert.Equal(5, SubmissionRules.MaxAttempts);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(40)]
    public void Network_unavailable_and_rejected_authentication_never_exhaust_the_attempts(int previousFailures)
    {
        var facts = new SubmissionFacts(SubmissionState.Submitting, Attempts: previousFailures);

        Assert.Equal(SubmissionState.Queued, SubmissionRules.Decide(facts, SubmissionEvent.NetworkUnavailable).Next);
        Assert.Equal(SubmissionState.Queued, SubmissionRules.Decide(facts, SubmissionEvent.AuthenticationFailure).Next);
    }

    [Fact]
    public void A_preflight_failure_needs_a_preflight_reason()
    {
        var queued = new SubmissionFacts(SubmissionState.Queued);

        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(queued, SubmissionEvent.PreflightFailed));
        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(queued, SubmissionEvent.PreflightFailed, SubmissionAttentionReason.RecipientsRejected));
        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(queued, SubmissionEvent.PreflightFailed, SubmissionAttentionReason.ScheduleMissed));
    }

    [Fact]
    public void A_permanent_failure_needs_a_server_rejection_reason()
    {
        var submitting = new SubmissionFacts(SubmissionState.Submitting);

        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(submitting, SubmissionEvent.PermanentFailure));
        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(submitting, SubmissionEvent.PermanentFailure, SubmissionAttentionReason.SenderDeleted));
        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(submitting, SubmissionEvent.PermanentFailure, SubmissionAttentionReason.TooManyTemporaryFailures));
    }

    [Fact]
    public void Other_events_take_no_reason()
    {
        Assert.Throws<ArgumentException>(() =>
            SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Scheduled), SubmissionEvent.ScheduleMissed, SubmissionAttentionReason.ScheduleMissed));
    }

    [Fact]
    public void Facts_have_an_attention_reason_exactly_when_the_submission_needs_attention()
    {
        Assert.Throws<ArgumentException>(() => SubmissionRules.Decide(new SubmissionFacts(SubmissionState.NeedsAttention), SubmissionEvent.Retry));
        Assert.Throws<ArgumentException>(() =>
            SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Queued, SubmissionAttentionReason.SenderDeleted), SubmissionEvent.Retry));
    }

    [Fact]
    public void A_restore_makes_every_unsent_submission_need_attention_and_leaves_the_others_alone()
    {
        foreach (SubmissionState unsent in (SubmissionState[])[SubmissionState.Scheduled, SubmissionState.Queued, SubmissionState.Submitting])
        {
            SubmissionTransition transition = SubmissionRules.Decide(new SubmissionFacts(unsent), SubmissionEvent.Restored);

            Assert.Equal(SubmissionState.NeedsAttention, transition.Next);
            Assert.Equal(SubmissionAttentionReason.Restored, transition.AttentionReason);
        }

        Assert.False(SubmissionRules.Decide(new SubmissionFacts(SubmissionState.OutcomeUnknown), SubmissionEvent.Restored).IsAllowed);
        Assert.False(SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Accepted), SubmissionEvent.Restored).IsAllowed);
        Assert.False(SubmissionRules.Decide(
            new SubmissionFacts(SubmissionState.NeedsAttention, SubmissionAttentionReason.RecipientsRejected),
            SubmissionEvent.Restored).IsAllowed);
    }

    [Fact]
    public void A_restored_submission_leaves_attention_only_by_the_users_choice_and_never_by_a_retry()
    {
        var restored = new SubmissionFacts(SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored);

        Assert.False(SubmissionRules.Decide(restored, SubmissionEvent.Retry).IsAllowed);
        Assert.False(SubmissionRules.Decide(restored, SubmissionEvent.ScheduleDue).IsAllowed);
        Assert.False(SubmissionRules.Decide(restored, SubmissionEvent.StartSubmission).IsAllowed);
        Assert.Equal(SubmissionState.Queued, SubmissionRules.Decide(restored, SubmissionEvent.SendNow).Next);
        Assert.Equal(SubmissionState.Scheduled, SubmissionRules.Decide(restored, SubmissionEvent.Reschedule).Next);
        Assert.True(SubmissionRules.Decide(restored, SubmissionEvent.Discard).DeletesSubmission);
    }

    [Fact]
    public void Every_attention_reason_comes_from_exactly_one_source()
    {
        foreach (SubmissionAttentionReason reason in Enum.GetValues<SubmissionAttentionReason>())
        {
            int sources = (SubmissionRules.IsPreflightReason(reason) ? 1 : 0)
                + (SubmissionRules.IsServerRejection(reason) ? 1 : 0)
                + (reason is SubmissionAttentionReason.TooManyTemporaryFailures or SubmissionAttentionReason.ScheduleMissed ? 1 : 0)
                + (reason == SubmissionAttentionReason.Restored ? 1 : 0);
            Assert.True(sources == 1, $"{reason} comes from {sources} sources");
        }
    }

    [Theory]
    [MemberData(nameof(ActionRows))]
    public void Each_state_lists_only_the_actions_of_the_state_table(string variant, SubmissionAction[] expected)
    {
        SubmissionFacts facts = Variants.Single(v => v.Name == variant).Facts;

        Assert.Equal(expected, SubmissionRules.AllowedActions(facts, SentCopyState.Done));
    }

    [Fact]
    public void Every_state_variant_has_its_actions_listed()
    {
        HashSet<string> listed = [.. ActionRows.Select(row => row.Data.Item1)];

        Assert.All(Variants.Where(v => v.Name != "Submitting/4"), variant => Assert.Contains(variant.Name, listed));
    }

    [Fact]
    public void An_accepted_submission_offers_only_retrying_a_failed_sent_copy()
    {
        var accepted = new SubmissionFacts(SubmissionState.Accepted);

        Assert.Equal([SubmissionAction.RetryCopy], SubmissionRules.AllowedActions(accepted, SentCopyState.Failed));
        foreach (SentCopyState state in Enum.GetValues<SentCopyState>().Where(state => state != SentCopyState.Failed))
        {
            Assert.Empty(SubmissionRules.AllowedActions(accepted, state));
        }
    }

    [Fact]
    public void No_action_is_offered_in_every_state_so_there_is_no_resend_everything()
    {
        Dictionary<SubmissionAction, int> offeredIn = Enum.GetValues<SubmissionAction>().ToDictionary(action => action, _ => 0);
        foreach ((_, SubmissionFacts facts) in Variants)
        {
            foreach (SubmissionAction action in SubmissionRules.AllowedActions(facts, SentCopyState.Failed))
            {
                offeredIn[action]++;
            }
        }

        Assert.All(offeredIn, pair => Assert.True(pair.Value < Variants.Length, $"{pair.Key} is offered in every state"));
        Assert.Equal(1, offeredIn[SubmissionAction.Resend]);
    }

    [Fact]
    public void The_sent_copy_starts_as_not_needed_when_the_server_saves_it_and_pending_otherwise()
    {
        Assert.Equal(SentCopyState.NotNeeded, SubmissionRules.CopyStateWhenAccepted(SentCopyPolicy.ServerSaves));
        Assert.Equal(SentCopyState.Pending, SubmissionRules.CopyStateWhenAccepted(SentCopyPolicy.CheckThenAppend));
        Assert.Equal(TimeSpan.FromSeconds(30), SubmissionRules.SentCopyCheckDelay);
    }

    [Fact]
    public void A_submission_error_takes_the_names_and_the_diagnostic_of_a_classified_mail_error()
    {
        SubmissionError error = SubmissionError.From(new MailError(MailErrorReason.Unreachable, "CONNECT ConnectionRefused"));

        Assert.Equal(new SubmissionError("Network", "Unreachable", "CONNECT ConnectionRefused"), error);
        Assert.Null(SubmissionError.Interrupted.Category);
        Assert.Equal("Interrupted", SubmissionError.Interrupted.Reason);
    }

    private static IEnumerable<SubmissionAttentionReason?> ReasonsFor(SubmissionEvent submissionEvent) => submissionEvent switch
    {
        SubmissionEvent.PreflightFailed => PreflightReasons.Select(reason => (SubmissionAttentionReason?)reason),
        SubmissionEvent.PermanentFailure => ServerRejections.Select(reason => (SubmissionAttentionReason?)reason),
        _ => [null],
    };

    private static Dictionary<(string, SubmissionEvent, SubmissionAttentionReason?), (SubmissionState?, SubmissionAttentionReason?)> BuildAllowed()
    {
        var table = new Dictionary<(string, SubmissionEvent, SubmissionAttentionReason?), (SubmissionState?, SubmissionAttentionReason?)>();
        void Add(string variant, SubmissionEvent submissionEvent, SubmissionState? next, SubmissionAttentionReason? reason = null, SubmissionAttentionReason? failure = null) =>
            table.Add((variant, submissionEvent, failure), (next, reason));

        // 排程中：到期、錯過、立即寄送、返回草稿；延後寄送另可變更時間
        foreach (string scheduled in (string[])["Scheduled/countdown", "Scheduled/delayed"])
        {
            Add(scheduled, SubmissionEvent.ScheduleDue, SubmissionState.Queued);
            Add(scheduled, SubmissionEvent.ScheduleMissed, SubmissionState.NeedsAttention, SubmissionAttentionReason.ScheduleMissed);
            Add(scheduled, SubmissionEvent.SendNow, SubmissionState.Queued);
            Add(scheduled, SubmissionEvent.ReturnToDraft, null);
        }

        Add("Scheduled/delayed", SubmissionEvent.Reschedule, SubmissionState.Scheduled);

        // 待送出：開始提交、提交前檢查失敗、返回草稿
        Add("Queued", SubmissionEvent.StartSubmission, SubmissionState.Submitting);
        foreach (SubmissionAttentionReason reason in PreflightReasons)
        {
            Add("Queued", SubmissionEvent.PreflightFailed, SubmissionState.NeedsAttention, reason, reason);
        }

        Add("Queued", SubmissionEvent.ReturnToDraft, null);

        // 提交中：每一種結果與在提交中結束；沒有任何使用者的動作
        foreach (string submitting in (string[])["Submitting/0", "Submitting/4"])
        {
            Add(submitting, SubmissionEvent.Accepted, SubmissionState.Accepted);
            Add(submitting, SubmissionEvent.NetworkUnavailable, SubmissionState.Queued);
            foreach (SubmissionAttentionReason reason in ServerRejections)
            {
                Add(submitting, SubmissionEvent.PermanentFailure, SubmissionState.NeedsAttention, reason, reason);
            }

            Add(submitting, SubmissionEvent.AuthenticationFailure, SubmissionState.Queued);
            Add(submitting, SubmissionEvent.OutcomeUnknown, SubmissionState.OutcomeUnknown);
            Add(submitting, SubmissionEvent.Interrupted, SubmissionState.OutcomeUnknown);
        }

        Add("Submitting/0", SubmissionEvent.RetryableFailure, SubmissionState.Queued);
        Add("Submitting/4", SubmissionEvent.RetryableFailure, SubmissionState.NeedsAttention, SubmissionAttentionReason.TooManyTemporaryFailures);

        // 結果待確認：核對找到、確認已寄出、重新寄送、返回草稿
        Add("OutcomeUnknown", SubmissionEvent.ReconciliationFound, SubmissionState.Accepted);
        Add("OutcomeUnknown", SubmissionEvent.ConfirmSent, SubmissionState.Accepted);
        Add("OutcomeUnknown", SubmissionEvent.Resend, SubmissionState.Queued);
        Add("OutcomeUnknown", SubmissionEvent.ReturnToDraft, null);

        // 還原：還沒寄出的（排程中、待送出、提交中）一律改為需要處理；結果待確認、需要處理與已接受不受影響
        foreach (string unfinished in (string[])["Scheduled/countdown", "Scheduled/delayed", "Queued", "Submitting/0", "Submitting/4"])
        {
            Add(unfinished, SubmissionEvent.Restored, SubmissionState.NeedsAttention, SubmissionAttentionReason.Restored);
        }

        // 需要處理：依原因。寄件者已被刪除只能返回草稿；排程已錯過是立即寄送或返回草稿；還原是立即寄送、重新選擇寄送時間、
        // 返回草稿或捨棄；其餘是重試、返回草稿、捨棄
        foreach (SubmissionAttentionReason reason in Enum.GetValues<SubmissionAttentionReason>())
        {
            string attention = $"NeedsAttention/{reason}";
            Add(attention, SubmissionEvent.ReturnToDraft, null);
            if (reason == SubmissionAttentionReason.ScheduleMissed)
            {
                Add(attention, SubmissionEvent.SendNow, SubmissionState.Queued);
            }
            else if (reason == SubmissionAttentionReason.Restored)
            {
                Add(attention, SubmissionEvent.SendNow, SubmissionState.Queued);
                Add(attention, SubmissionEvent.Reschedule, SubmissionState.Scheduled);
                Add(attention, SubmissionEvent.Discard, null);
            }
            else if (reason != SubmissionAttentionReason.SenderDeleted)
            {
                Add(attention, SubmissionEvent.Retry, SubmissionState.Queued);
                Add(attention, SubmissionEvent.Discard, null);
            }
        }

        return table;
    }

    private static string Describe(SubmissionState? next, SubmissionAttentionReason? reason) =>
        next is null ? "deleted" : reason is null ? next.ToString()! : $"{next} ({reason})";

    private static string Describe(SubmissionTransition transition) =>
        !transition.IsAllowed ? $"rejected in {transition.Current}" : Describe(transition.Next, transition.AttentionReason);
}
