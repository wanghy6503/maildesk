using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>
/// 預算：每日與每月、費用與 token；估計超過時不送出；用量回報後以實際值記帳；費用未知時是未知而不是零。
/// 測試的請求估計為 23 個輸入 token（指令 10、郵件 13），加上輸出上限 100，每次送出前的估計是 123。
/// </summary>
public sealed class AiGatewayBudgetTests : IDisposable
{
    private const long Estimate = 123;

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void The_request_estimate_matches_the_documented_conversion()
    {
        Assert.Equal(Estimate - 100, AiTokenEstimator.Estimate(AiGatewayFixture.Definition().Segments[0].Request));
    }

    [Fact]
    public async Task An_estimate_above_the_daily_token_limit_fails_while_queued_and_sends_nothing()
    {
        _fixture.AddLocalModel();
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyTokenLimit = Estimate - 1 });

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single(final.Failures).Reason);
        Assert.Null(final.StartedAt);
        Assert.Empty(_fixture.Adapter.Calls);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage"));

        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyTokenLimit = Estimate });
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
    }

    [Fact]
    public async Task Reported_usage_is_charged_with_the_actual_values()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Default = FakeAiAdapter.Reply("OK", new AiUsage(1000, 500));
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyTokenLimit = 2000 });

        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        AiTaskSnapshot third = await RunAsync();

        // 以估計記帳的話已用 246，還遠低於上限；以實際值記帳是 3,000，第三次送不出去
        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single(third.Failures).Reason);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal([1500L, 1500L], _fixture.Query<long>("SELECT charged_tokens FROM ai_usage ORDER BY id"));
    }

    [Fact]
    public async Task The_daily_limit_resets_at_local_midnight_and_the_monthly_limit_at_the_first_of_the_month()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Default = FakeAiAdapter.Reply("OK", new AiUsage(1000, 500));
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);

        _fixture.Clock.Set(new DateTimeOffset(2026, 12, 16, 0, 0, 1, TimeSpan.Zero));
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyTokenLimit = 1600 });
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);

        _fixture.Clock.Set(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero));
        _fixture.Settings.SetBudget(new AiBudgetSettings { MonthlyTokenLimit = 3100 });
        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single((await RunAsync()).Failures).Reason);

        _fixture.Clock.Set(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
    }

    [Fact]
    public async Task Cost_limits_use_the_model_prices_and_record_the_cost()
    {
        _fixture.AddLocalModel(inputPrice: 1m, outputPrice: 2m);
        _fixture.Adapter.Default = FakeAiAdapter.Reply("OK", new AiUsage(1000, 500));
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyCostLimit = 0.0025m });

        AiTaskSnapshot first = await RunAsync();
        AiTaskSnapshot second = await RunAsync();
        AiTaskSnapshot third = await RunAsync();

        Assert.Equal(0.002m, first.Usage.CostUsd);
        Assert.Equal(AiTaskState.Completed, second.State);
        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single(third.Failures).Reason);
        Assert.Equal([2_000_000L, 2_000_000L], _fixture.Query<long>("SELECT cost_nanousd FROM ai_usage ORDER BY id"));
        Assert.Equal([2_000_000L, 2_000_000L], _fixture.Query<long>("SELECT charged_cost_nanousd FROM ai_usage ORDER BY id"));

        _fixture.Settings.SetBudget(new AiBudgetSettings { MonthlyCostLimit = 0.0043m });
        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single((await RunAsync()).Failures).Reason);
    }

    [Fact]
    public async Task A_model_without_prices_has_an_unknown_cost_and_is_limited_only_by_tokens()
    {
        _fixture.AddLocalModel();
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyCostLimit = 0.000001m, MonthlyCostLimit = 0m });

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(10, final.Usage.InputTokens);
        Assert.Null(final.Usage.CostUsd);
        (long? cost, long? charged) = _fixture.Query<(long?, long?)>("SELECT cost_nanousd, charged_cost_nanousd FROM ai_usage").Single();
        Assert.Null(cost);
        Assert.Null(charged);
        AiUsageOverview overview = await _fixture.Gateway.GetUsageAsync(Token);
        Assert.Equal(1, overview.Today.CallsWithUnknownCost);
        Assert.Equal(0m, overview.Today.CostUsd);
    }

    [Fact]
    public async Task Without_reported_usage_the_tokens_and_cost_are_unknown_and_the_budget_charges_the_estimate()
    {
        _fixture.AddLocalModel(inputPrice: 1m, outputPrice: 2m);
        _fixture.Adapter.Default = FakeAiAdapter.Sequence(
            new AiTextDelta("OK"),
            new AiResponseCompleted(AiFinishReason.EndTurn, AiMessage.User("OK") with { Role = AiRole.Assistant }));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Null(final.Usage.InputTokens);
        Assert.Null(final.Usage.OutputTokens);
        Assert.Null(final.Usage.CostUsd);
        (long? input, long? cost, long chargedTokens, long? chargedCost) = _fixture
            .Query<(long?, long?, long, long?)>("SELECT input_tokens, cost_nanousd, charged_tokens, charged_cost_nanousd FROM ai_usage")
            .Single();
        Assert.Null(input);
        Assert.Null(cost);
        Assert.Equal(Estimate - 100 + 1, chargedTokens);
        Assert.Equal(25_000L, chargedCost);
        AiUsageOverview overview = await _fixture.Gateway.GetUsageAsync(Token);
        Assert.Equal(Estimate - 100 + 1, overview.Today.Tokens);
        Assert.Equal(1, overview.Today.CallsWithUnknownCost);
    }

    [Fact]
    public async Task A_request_rejected_before_any_response_costs_a_known_zero()
    {
        _fixture.AddLocalModel(inputPrice: 1m, outputPrice: 2m);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.InvalidRequest, 400)));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiUsageTotals.Zero, final.Usage);
        Assert.Equal((0L, 0L, 0L, 0L), _fixture.Query<(long, long, long, long)>("SELECT input_tokens, output_tokens, cost_nanousd, charged_tokens FROM ai_usage").Single());
    }

    [Fact]
    public async Task Calls_in_flight_hold_their_estimate_so_concurrent_tasks_cannot_overrun_the_budget()
    {
        _fixture.AddRemoteModel();
        _fixture.Settings.SetBudget(new AiBudgetSettings { DailyTokenLimit = 2 * Estimate - 1 });
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));

        IAiTask first = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await started.Task.WaitAsync(Token);
        AiTaskSnapshot second = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);
        gate.SetResult();

        Assert.Equal(AiFailureReason.BudgetExceeded, Assert.Single(second.Failures).Reason);
        Assert.Equal(AiTaskState.Completed, (await first.Completion.WaitAsync(Token)).State);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task The_overview_reports_today_and_this_month()
    {
        _fixture.AddLocalModel(inputPrice: 1m, outputPrice: 2m);
        _fixture.Adapter.Default = FakeAiAdapter.Reply("OK", new AiUsage(1000, 500));
        _fixture.Clock.Set(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        await RunAsync();
        _fixture.Clock.Set(AiGatewayFixture.Start);
        await RunAsync();
        _fixture.Settings.SetBudget(new AiBudgetSettings { MonthlyCostLimit = 5m });

        AiUsageOverview overview = await _fixture.Gateway.GetUsageAsync(Token);

        Assert.Equal(new AiUsagePeriod(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero), 1, 1500, 0.002m, 0), overview.Today);
        Assert.Equal(new AiUsagePeriod(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 2, 3000, 0.004m, 0), overview.ThisMonth);
        Assert.Equal(5m, overview.Budget.MonthlyCostLimit);
    }

    private async Task<AiTaskSnapshot> RunAsync() =>
        await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);
}
