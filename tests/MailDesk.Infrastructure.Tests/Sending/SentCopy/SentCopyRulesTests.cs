using MailDesk.Core.Sending;

namespace MailDesk.Infrastructure.Tests.Sending.SentCopy;

/// <summary>
/// 寄件副本狀態機的轉換表：等待 → 核對中 → 完成或附加中 → 完成、結果不明（再核對）、等待（重試）或失敗；
/// 失敗只能由使用者重試副本。明確失敗依 1、5、15 分鐘重試，再失敗一次就是失敗。
/// </summary>
public sealed class SentCopyRulesTests
{
    public static TheoryData<SentCopyState, SentCopyEvent, int, SentCopyState?> Rows => new()
    {
        { SentCopyState.Pending, SentCopyEvent.CheckStarted, 0, SentCopyState.Checking },
        { SentCopyState.Checking, SentCopyEvent.CheckStarted, 0, SentCopyState.Checking },
        { SentCopyState.Checking, SentCopyEvent.Found, 0, SentCopyState.Done },
        { SentCopyState.Checking, SentCopyEvent.AppendStarted, 0, SentCopyState.Appending },
        { SentCopyState.Appending, SentCopyEvent.Appended, 0, SentCopyState.Done },
        { SentCopyState.Appending, SentCopyEvent.AppendOutcomeUnknown, 0, SentCopyState.OutcomeUnknown },
        { SentCopyState.Appending, SentCopyEvent.AppendAbandoned, 0, SentCopyState.Pending },
        { SentCopyState.OutcomeUnknown, SentCopyEvent.Found, 0, SentCopyState.Done },
        { SentCopyState.OutcomeUnknown, SentCopyEvent.AppendStarted, 0, SentCopyState.Appending },

        // 明確失敗：第 1 到 3 次回到等待，第 4 次是失敗
        { SentCopyState.Appending, SentCopyEvent.ExplicitFailure, 0, SentCopyState.Pending },
        { SentCopyState.Checking, SentCopyEvent.ExplicitFailure, 2, SentCopyState.Pending },
        { SentCopyState.OutcomeUnknown, SentCopyEvent.ExplicitFailure, 3, SentCopyState.Failed },
        { SentCopyState.Pending, SentCopyEvent.CannotSave, 0, SentCopyState.Failed },
        { SentCopyState.Failed, SentCopyEvent.RetryCopy, 3, SentCopyState.Pending },

        // 不允許：附加之前一定先核對、結果不明一定先核對、已結束的不再改變
        { SentCopyState.Pending, SentCopyEvent.AppendStarted, 0, null },
        { SentCopyState.OutcomeUnknown, SentCopyEvent.CheckStarted, 0, null },
        { SentCopyState.Pending, SentCopyEvent.Appended, 0, null },
        { SentCopyState.Done, SentCopyEvent.CheckStarted, 0, null },
        { SentCopyState.Done, SentCopyEvent.RetryCopy, 0, null },
        { SentCopyState.NotNeeded, SentCopyEvent.CheckStarted, 0, null },
        { SentCopyState.NotNeeded, SentCopyEvent.RetryCopy, 0, null },
        { SentCopyState.NotStarted, SentCopyEvent.CheckStarted, 0, null },
        { SentCopyState.Failed, SentCopyEvent.CheckStarted, 0, null },
        { SentCopyState.Pending, SentCopyEvent.RetryCopy, 0, null },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_event_moves_the_sent_copy_only_where_the_state_machine_allows_it(SentCopyState current, SentCopyEvent copyEvent, int failures, SentCopyState? expected) =>
        Assert.Equal(expected, SentCopyRules.Decide(current, copyEvent, failures));

    [Fact]
    public void Explicit_failures_are_retried_after_one_five_and_fifteen_minutes_and_then_fail()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), SentCopyRules.RetryDelay(1));
        Assert.Equal(TimeSpan.FromMinutes(5), SentCopyRules.RetryDelay(2));
        Assert.Equal(TimeSpan.FromMinutes(15), SentCopyRules.RetryDelay(3));
        Assert.Null(SentCopyRules.RetryDelay(4));
        Assert.Equal(3, SentCopyRules.MaxRetries);
        Assert.Throws<ArgumentOutOfRangeException>(() => SentCopyRules.RetryDelay(0));
    }

    [Fact]
    public void A_late_duplicate_is_looked_for_during_ten_minutes_after_the_append() =>
        Assert.Equal(TimeSpan.FromMinutes(10), SentCopyRules.DuplicateWindow);
}
