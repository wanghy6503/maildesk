using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>
/// 重試：只在還沒有輸出、伺服器明確表示可以重試（429、503、529 或帶等待時間）時，最多 2 次；
/// 等待時間超過上限時不重試並帶上可以再試的時間；其他錯誤與已有輸出時不重試。
/// </summary>
public sealed class AiGatewayRetryTests : IDisposable
{
    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Rate_limiting_with_a_short_retry_after_is_retried_and_every_attempt_is_recorded()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.RateLimited, 429, retryAfter: TimeSpan.FromMilliseconds(30))),
            FakeAiAdapter.Reply("OK"));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal(new AiUsageTotals(10, 5, null), final.Usage);
        Assert.Equal(
            [((long?)0, (string?)null), (10, "end_turn")],
            _fixture.Query<(long?, string?)>("SELECT input_tokens, finish_reason FROM ai_usage ORDER BY id"));
    }

    [Theory]
    [InlineData(AiFailureKind.RateLimited, 429)]
    [InlineData(AiFailureKind.Overloaded, 503)]
    [InlineData(AiFailureKind.Overloaded, 529)]
    public async Task Retryable_statuses_without_retry_after_are_retried_twice_with_the_default_delays(AiFailureKind kind, int status)
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Default = FakeAiAdapter.Fail(FakeAiAdapter.Error(kind, status));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(status, Assert.Single(final.Failures).StatusCode);
        Assert.Equal(3, _fixture.Adapter.Calls.Count);
        Assert.Equal(3L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage"));
    }

    [Fact]
    public async Task An_overloaded_service_that_recovers_completes_on_the_retry()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.Overloaded, 529)), FakeAiAdapter.Reply("OK"));

        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
    }

    [Fact]
    public async Task A_retry_after_beyond_the_limit_is_not_retried_and_tells_when_to_try_again()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.RateLimited, 429, retryAfter: TimeSpan.FromSeconds(90))));

        AiTaskSnapshot final = await RunAsync();

        AiFailure failure = Assert.Single(final.Failures);
        Assert.Equal(AiFailureReason.RateLimited, failure.Reason);
        Assert.Equal(AiGatewayFixture.Start + TimeSpan.FromSeconds(90), failure.RetryAt);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task Any_error_carrying_a_retry_after_is_retried()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500, retryAfter: TimeSpan.Zero)), FakeAiAdapter.Reply("OK"));

        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
    }

    [Theory]
    [InlineData(AiFailureKind.ServerError, 500)]
    [InlineData(AiFailureKind.ServerError, 502)]
    [InlineData(AiFailureKind.Network, null)]
    [InlineData(AiFailureKind.Authentication, 401)]
    [InlineData(AiFailureKind.InvalidRequest, 400)]
    public async Task Other_errors_are_not_retried(AiFailureKind kind, int? status)
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Default = FakeAiAdapter.Fail(FakeAiAdapter.Error(kind, status));

        Assert.Equal(AiTaskState.Failed, (await RunAsync()).State);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_retryable_error_after_output_is_not_retried_and_leaves_an_incomplete_result()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.FailAfter(FakeAiAdapter.Error(AiFailureKind.Overloaded, 529), new AiTextDelta("half")));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Equal(AiFailureReason.Overloaded, Assert.Single(final.Gaps).Failure!.Reason);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_timeout_is_not_retried()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { LocalFirstEventTimeout = TimeSpan.FromMilliseconds(200) };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall());

        Assert.Equal(AiFailureReason.Timeout, Assert.Single((await RunAsync()).Failures).Reason);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_failure_is_not_retried_on_another_provider()
    {
        _fixture.AddLocalModel();
        _fixture.AddRemoteModel();
        _fixture.Adapter.Default = FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500));

        Assert.Equal(AiTaskState.Failed, (await RunAsync()).State);
        Assert.Equal(["http://127.0.0.1:11434/v1"], _fixture.Adapter.Calls.Select(c => c.Connection.BaseAddress.ToString()));
        Assert.Empty(_fixture.Consent.Requests);
    }

    private async Task<AiTaskSnapshot> RunAsync() =>
        await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);
}
