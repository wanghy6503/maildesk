using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>佇列：互動優先於背景、並行上限（遠端與本機）與取消排隊中的任務。</summary>
public sealed class AiGatewayQueueTests : IDisposable
{
    /// <summary>斷言「沒有開始」之前讓背景的工作有機會（錯誤地）開始的時間。</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(200);

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task An_interactive_task_waiting_behind_a_local_call_runs_before_an_earlier_background_task()
    {
        _fixture.AddLocalModel();
        (TaskCompletionSource gate, TaskCompletionSource started) = Gate();
        IAiTask first = await StartAsync("first", AiPriority.Interactive);
        await started.Task.WaitAsync(Token);

        IAiTask background = await StartAsync("background", AiPriority.Background);
        IAiTask interactive = await StartAsync("interactive", AiPriority.Interactive);
        await Task.Delay(Settle, Token);
        Assert.Equal(AiTaskState.Queued, background.Current.State);
        Assert.Equal(AiTaskState.Queued, interactive.Current.State);

        gate.SetResult();
        await Task.WhenAll(first.Completion, background.Completion, interactive.Completion).WaitAsync(Token);

        Assert.Equal(["first", "interactive", "background"], Texts());
    }

    [Fact]
    public async Task A_remote_provider_runs_two_interactive_calls_and_background_waits_while_interactive_work_is_waiting()
    {
        _fixture.AddRemoteModel();
        (TaskCompletionSource gate1, TaskCompletionSource started1) = Gate();
        (TaskCompletionSource gate2, TaskCompletionSource started2) = Gate();
        IAiTask one = await StartAsync("one", AiPriority.Interactive);
        IAiTask two = await StartAsync("two", AiPriority.Interactive);
        await Task.WhenAll(started1.Task, started2.Task).WaitAsync(Token);

        (TaskCompletionSource gate3, TaskCompletionSource started3) = Gate();
        IAiTask three = await StartAsync("three", AiPriority.Interactive);
        IAiTask background = await StartAsync("background", AiPriority.Background);
        await Task.Delay(Settle, Token);

        // 互動的名額滿了：第三個互動任務等待，背景任務雖然有自己的名額，也因為有互動任務在等待而不開始
        Assert.Equal(["one", "two"], Texts());
        Assert.Equal(AiTaskState.Queued, three.Current.State);
        Assert.Equal(AiTaskState.Queued, background.Current.State);

        gate1.SetResult();
        await started3.Task.WaitAsync(Token);
        AiTaskSnapshot backgroundDone = await background.Completion.WaitAsync(Token);

        // 沒有互動任務在等待之後，背景任務使用自己的名額，與兩個互動呼叫同時執行
        Assert.Equal(AiTaskState.Completed, backgroundDone.State);
        Assert.Equal(AiTaskState.Running, two.Current.State);
        Assert.Equal(AiTaskState.Running, three.Current.State);
        gate2.SetResult();
        gate3.SetResult();
        await Task.WhenAll(one.Completion, two.Completion, three.Completion).WaitAsync(Token);
    }

    [Fact]
    public async Task A_remote_provider_runs_one_background_call_at_a_time()
    {
        _fixture.AddRemoteModel();
        (TaskCompletionSource gate, TaskCompletionSource started) = Gate();
        IAiTask first = await StartAsync("first", AiPriority.Background);
        await started.Task.WaitAsync(Token);

        IAiTask second = await StartAsync("second", AiPriority.Background);
        await Task.Delay(Settle, Token);
        Assert.Equal(["first"], Texts());
        Assert.Equal(AiTaskState.Queued, second.Current.State);

        gate.SetResult();
        Assert.Equal(AiTaskState.Completed, (await second.Completion.WaitAsync(Token)).State);
        await first.Completion.WaitAsync(Token);
    }

    [Fact]
    public async Task All_local_providers_together_run_one_call_at_a_time()
    {
        _fixture.AddLocalModel();
        AiProviderSettings other = _fixture.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Other local", "http://localhost:1234/v1", apiKey: null);
        AiModelProfile otherModel = _fixture.AddModel(other, null, null, 100, AiModelCapabilities.Streaming);
        (TaskCompletionSource gate, TaskCompletionSource started) = Gate();
        IAiTask first = await StartAsync("first", AiPriority.Interactive);
        await started.Task.WaitAsync(Token);

        IAiTask second = await _fixture.Gateway.StartTaskAsync(Definition("second", AiPriority.Interactive) with { Model = otherModel.Id }, Token);
        await Task.Delay(Settle, Token);
        Assert.Equal(["first"], Texts());
        Assert.Equal(AiTaskState.Queued, second.Current.State);

        gate.SetResult();
        Assert.Equal(AiTaskState.Completed, (await second.Completion.WaitAsync(Token)).State);
        Assert.Equal("http://localhost:1234/v1", _fixture.Adapter.Calls[1].Connection.BaseAddress.ToString().TrimEnd('/'));
        await first.Completion.WaitAsync(Token);
    }

    [Fact]
    public async Task Cancelling_a_queued_task_removes_it_from_the_queue_without_sending_anything()
    {
        _fixture.AddLocalModel();
        (TaskCompletionSource gate, TaskCompletionSource started) = Gate();
        IAiTask first = await StartAsync("first", AiPriority.Interactive);
        await started.Task.WaitAsync(Token);
        IAiTask queued = await StartAsync("queued", AiPriority.Interactive);
        IAiTask next = await StartAsync("next", AiPriority.Interactive);
        await Task.Delay(Settle, Token);

        queued.Cancel();
        AiTaskSnapshot cancelled = await queued.Completion.WaitAsync(Token);
        gate.SetResult();
        await Task.WhenAll(first.Completion, next.Completion).WaitAsync(Token);

        Assert.Equal(AiTaskState.Cancelled, cancelled.State);
        Assert.Equal(AiCancelReason.User, cancelled.CancelReason);
        Assert.Null(cancelled.StartedAt);
        Assert.Equal(["first", "next"], Texts());
        Assert.Equal(
            ("cancelled", (long?)null),
            _fixture.Query<(string, long?)>("SELECT state, started_at FROM ai_task WHERE id = @id", new { id = queued.Id.Value }).Single());
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage WHERE task_id = @id", new { id = queued.Id.Value }));
    }

    private (TaskCompletionSource Gate, TaskCompletionSource Started) Gate()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));
        return (gate, started);
    }

    private Task<IAiTask> StartAsync(string text, AiPriority priority) =>
        _fixture.Gateway.StartTaskAsync(Definition(text, priority), Token);

    private static AiTaskDefinition Definition(string text, AiPriority priority) => AiGatewayFixture.Definition(text, priority: priority);

    private List<string> Texts() => [.. _fixture.Adapter.Calls.Select(c => ((AiTextContent)c.Request.Messages[0].Content[0]).Text)];
}
