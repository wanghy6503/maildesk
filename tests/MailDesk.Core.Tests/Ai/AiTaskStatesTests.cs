using MailDesk.Core.Ai;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiTaskStatesTests
{
    private static readonly HashSet<(AiTaskState, AiTaskState)> Allowed =
    [
        (AiTaskState.Queued, AiTaskState.Running),
        (AiTaskState.Queued, AiTaskState.Cancelled),
        (AiTaskState.Queued, AiTaskState.Failed),
        (AiTaskState.Running, AiTaskState.Completed),
        (AiTaskState.Running, AiTaskState.Incomplete),
        (AiTaskState.Running, AiTaskState.Failed),
        (AiTaskState.Running, AiTaskState.Cancelled),
    ];

    public static TheoryData<AiTaskState, AiTaskState, bool> EveryPair()
    {
        var data = new TheoryData<AiTaskState, AiTaskState, bool>();
        foreach (AiTaskState from in Enum.GetValues<AiTaskState>())
        {
            foreach (AiTaskState to in Enum.GetValues<AiTaskState>())
            {
                data.Add(from, to, Allowed.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryPair))]
    public void Only_the_documented_transitions_are_allowed(AiTaskState from, AiTaskState to, bool allowed)
    {
        Assert.Equal(allowed, AiTaskStates.CanTransition(from, to));
    }

    [Theory]
    [InlineData(AiTaskState.Queued, false)]
    [InlineData(AiTaskState.Running, false)]
    [InlineData(AiTaskState.Completed, true)]
    [InlineData(AiTaskState.Incomplete, true)]
    [InlineData(AiTaskState.Failed, true)]
    [InlineData(AiTaskState.Cancelled, true)]
    public void Finished_states_are_the_four_terminal_states(AiTaskState state, bool finished)
    {
        Assert.Equal(finished, AiTaskStates.IsFinished(state));
    }

    [Theory]
    [InlineData(AiFailureReason.NotConfigured, true)]
    [InlineData(AiFailureReason.KeyUnavailable, true)]
    [InlineData(AiFailureReason.KeyNotConfirmed, true)]
    [InlineData(AiFailureReason.ConsentRequired, true)]
    [InlineData(AiFailureReason.BudgetExceeded, true)]
    [InlineData(AiFailureReason.CapabilityMissing, true)]
    [InlineData(AiFailureReason.Authentication, false)]
    [InlineData(AiFailureReason.Network, false)]
    [InlineData(AiFailureReason.Timeout, false)]
    [InlineData(AiFailureReason.Refusal, false)]
    [InlineData(AiFailureReason.RateLimited, false)]
    public void Only_configuration_consent_and_budget_failures_happen_before_anything_is_sent(AiFailureReason reason, bool whileQueued)
    {
        Assert.Equal(whileQueued, AiTaskStates.CanFailWhileQueued(reason));
    }

    [Fact]
    public void Usage_totals_are_unknown_as_soon_as_one_part_is_unknown()
    {
        AiUsageTotals known = new(10, 5, 0.25m);
        AiUsageTotals unknownCost = new(3, 1, null);

        AiUsageTotals sum = AiUsageTotals.Zero.Add(known).Add(unknownCost);

        Assert.Equal(13, sum.InputTokens);
        Assert.Equal(6, sum.OutputTokens);
        Assert.Null(sum.CostUsd);
        Assert.Equal(0m, AiUsageTotals.Zero.CostUsd);
    }
}
