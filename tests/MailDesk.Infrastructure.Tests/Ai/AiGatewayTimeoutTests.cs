using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>分段逾時：第一個事件、事件間隔與整體；沒有輸出時是失敗，已有輸出時是未完整。</summary>
public sealed class AiGatewayTimeoutTests : IDisposable
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task No_first_event_in_time_fails_the_task_with_a_timeout()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { LocalFirstEventTimeout = Short, IdleTimeout = Long, InteractiveTotalTimeout = Long };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall());

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiFailureReason.Timeout, Assert.Single(final.Failures).Reason);
        Assert.NotNull(final.StartedAt);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_gap_between_events_after_output_leaves_an_incomplete_result()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { LocalFirstEventTimeout = Long, IdleTimeout = Short, InteractiveTotalTimeout = Long };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall(new AiTextDelta("partial")));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Incomplete, final.State);
        AiTaskGap gap = Assert.Single(final.Gaps);
        Assert.Equal(AiGapKind.Interrupted, gap.Kind);
        Assert.Equal(AiFailureReason.Timeout, gap.Failure!.Reason);
        Assert.Equal("partial", final.Text);
    }

    [Fact]
    public async Task A_gap_between_events_without_output_fails()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { LocalFirstEventTimeout = Long, IdleTimeout = Short, InteractiveTotalTimeout = Long };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall(new AiUsageReported(new AiUsage(12, null))));

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiFailureReason.Timeout, Assert.Single(final.Failures).Reason);
        Assert.Equal(12, final.Usage.InputTokens);
    }

    [Fact]
    public async Task The_overall_limit_stops_a_stream_that_keeps_sending_events()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { LocalFirstEventTimeout = Long, IdleTimeout = Long, InteractiveTotalTimeout = TimeSpan.FromMilliseconds(500) };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Trickle(TimeSpan.FromMilliseconds(50), new AiTextDelta(".")),
            FakeAiAdapter.Trickle(TimeSpan.FromMilliseconds(50), new AiUsageReported(new AiUsage(1, null))));

        AiTaskSnapshot withOutput = await RunAsync();
        AiTaskSnapshot withoutOutput = await RunAsync();

        Assert.Equal(AiTaskState.Incomplete, withOutput.State);
        Assert.Equal(AiFailureReason.Timeout, Assert.Single(withOutput.Gaps).Failure!.Reason);
        Assert.StartsWith("...", withOutput.Text, StringComparison.Ordinal);
        Assert.Equal(AiTaskState.Failed, withoutOutput.State);
        Assert.Equal(AiFailureReason.Timeout, Assert.Single(withoutOutput.Failures).Reason);
    }

    [Fact]
    public async Task A_local_endpoint_gets_the_longer_first_event_limit()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with { FirstEventTimeout = Short, LocalFirstEventTimeout = Long, IdleTimeout = Long, InteractiveTotalTimeout = Long };
        AiModelProfile local = _fixture.AddLocalModel();
        AiModelProfile remote = _fixture.AddRemoteModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Delayed(TimeSpan.FromMilliseconds(900)), FakeAiAdapter.Delayed(TimeSpan.FromMilliseconds(900)));

        AiTaskSnapshot slowLocal = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition() with { Model = local.Id }, Token)).Completion.WaitAsync(Token);
        AiTaskSnapshot slowRemote = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition() with { Model = remote.Id }, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, slowLocal.State);
        Assert.Equal(AiTaskState.Failed, slowRemote.State);
        Assert.Equal(AiFailureReason.Timeout, Assert.Single(slowRemote.Failures).Reason);
    }

    [Fact]
    public async Task Background_calls_get_the_longer_overall_limit()
    {
        _fixture.Options = AiGatewayFixture.FastOptions with
        {
            LocalFirstEventTimeout = Long,
            IdleTimeout = Long,
            InteractiveTotalTimeout = TimeSpan.FromMilliseconds(400),
            BackgroundTotalTimeout = Long,
        };
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Trickle(TimeSpan.FromMilliseconds(50), new AiTextDelta("."), count: 20),
            FakeAiAdapter.Trickle(TimeSpan.FromMilliseconds(50), new AiTextDelta("."), count: 20));

        AiTaskSnapshot interactive = await RunAsync();
        AiTaskSnapshot background = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(priority: AiPriority.Background), Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, interactive.State);
        Assert.Equal(AiTaskState.Completed, background.State);
        Assert.Equal(new string('.', 20), background.Text);
    }

    private async Task<AiTaskSnapshot> RunAsync() =>
        await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);
}
