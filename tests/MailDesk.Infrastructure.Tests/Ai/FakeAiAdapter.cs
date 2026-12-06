using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>配接器收到的一次呼叫。</summary>
internal sealed record FakeCall(AiConnection Connection, AiModelSettings Model, AiModelRequest Request);

/// <summary>一次呼叫的行為：以收到的呼叫與取消產生事件串流。</summary>
internal delegate IAsyncEnumerable<AiStreamEvent> FakeBehavior(FakeCall call, CancellationToken cancellationToken);

/// <summary>
/// 可以編寫行為的配接器：依序取出排好的行為，沒有時使用 <see cref="Default"/>；記錄收到的每一次呼叫（含金鑰與請求），
/// 讓測試檢查「沒有送出任何請求」與「送出的是什麼」。行為一律遵守取消。
/// </summary>
internal sealed class FakeAiAdapter(AiProviderKind kind = AiProviderKind.OpenAiCompatible) : IAiProviderAdapter
{
    private readonly ConcurrentQueue<FakeBehavior> _script = new();
    private readonly List<FakeCall> _calls = [];

    public AiProviderKind Kind => kind;

    /// <summary>沒有排好的行為時使用；預設回覆 <c>OK</c>。</summary>
    public FakeBehavior Default { get; set; } = Reply("OK");

    /// <summary>列出模型的結果。</summary>
    public Func<AiConnection, CancellationToken, Task<AiModelListResult>> Models { get; set; } =
        (_, _) => Task.FromResult(new AiModelListResult(true, [new AiModelInfo("model-a", "Model A")]));

    public IReadOnlyList<FakeCall> Calls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    public int ModelListCalls { get; private set; }

    public void Enqueue(params FakeBehavior[] behaviors)
    {
        foreach (FakeBehavior behavior in behaviors)
        {
            _script.Enqueue(behavior);
        }
    }

    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiModelSettings model, AiModelRequest request, CancellationToken cancellationToken)
    {
        var call = new FakeCall(connection, model, request);
        lock (_calls)
        {
            _calls.Add(call);
        }

        return (_script.TryDequeue(out FakeBehavior? behavior) ? behavior : Default)(call, cancellationToken);
    }

    public Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken)
    {
        ModelListCalls++;
        return Models(connection, cancellationToken);
    }

    /// <summary>以文字回覆並正常結束；預設回報 10 個輸入與 5 個輸出 token。</summary>
    public static FakeBehavior Reply(string text, AiUsage? usage = null, AiFinishReason reason = AiFinishReason.EndTurn, string? responseModel = "served-model", string? refusalCategory = null) =>
        (_, cancellationToken) => Events([
            new AiTextDelta(text),
            new AiUsageReported(usage ?? new AiUsage(10, 5)),
            new AiResponseCompleted(reason, new AiMessage(AiRole.Assistant, [new AiTextContent(text)]), responseModel, refusalCategory)], cancellationToken);

    /// <summary>依序產生事件，之後正常結束串流（不補上結束事件）。</summary>
    public static FakeBehavior Sequence(params AiStreamEvent[] events) => (_, cancellationToken) => Events(events, cancellationToken);

    /// <summary>在第一個事件之前擲出例外（HTTP 層的失敗）。</summary>
    public static FakeBehavior Fail(AiModelException exception) => (_, cancellationToken) => Throwing([], exception, cancellationToken);

    /// <summary>產生事件之後擲出例外（串流中途的錯誤）。</summary>
    public static FakeBehavior FailAfter(AiModelException exception, params AiStreamEvent[] events) => (_, cancellationToken) => Throwing(events, exception, cancellationToken);

    /// <summary>產生事件之後一直等待，直到取消（測試逾時）。</summary>
    public static FakeBehavior Stall(params AiStreamEvent[] events) => (_, cancellationToken) => Stalling(events, cancellationToken);

    /// <summary>等 <paramref name="gate"/> 完成之後才回覆；<paramref name="started"/> 在呼叫開始時完成。</summary>
    public static FakeBehavior Gated(TaskCompletionSource gate, TaskCompletionSource? started = null, string text = "OK") =>
        (call, cancellationToken) => GatedReply(gate, started, text, cancellationToken);

    /// <summary>
    /// 每隔 <paramref name="interval"/> 產生一次 <paramref name="each"/>；<paramref name="count"/> 次之後正常結束並回覆（沒有指定時一直產生到取消）。
    /// </summary>
    public static FakeBehavior Trickle(TimeSpan interval, AiStreamEvent each, int? count = null) =>
        (_, cancellationToken) => Trickling(interval, each, count, cancellationToken);

    /// <summary>等待 <paramref name="delay"/> 之後才回覆（模擬正在載入的本機模型）。</summary>
    public static FakeBehavior Delayed(TimeSpan delay, string text = "OK") =>
        (call, cancellationToken) => DelayedReply(delay, text, cancellationToken);

    public static AiModelException Error(AiFailureKind kind, int? status = null, TimeSpan? retryAfter = null, string? serverType = null) =>
        new(kind, $"Simulated {kind}.") { StatusCode = status, RetryAfter = retryAfter, ServerErrorType = serverType };

    private static async IAsyncEnumerable<AiStreamEvent> Trickling(TimeSpan interval, AiStreamEvent each, int? count, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (int i = 0; count is null || i < count; i++)
        {
            await Task.Delay(interval, cancellationToken);
            yield return each;
        }

        yield return new AiUsageReported(new AiUsage(10, 5));
        yield return new AiResponseCompleted(AiFinishReason.EndTurn, new AiMessage(AiRole.Assistant, []));
    }

    private static async IAsyncEnumerable<AiStreamEvent> DelayedReply(TimeSpan delay, string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Delay(delay, cancellationToken);
        yield return new AiTextDelta(text);
        yield return new AiResponseCompleted(AiFinishReason.EndTurn, new AiMessage(AiRole.Assistant, [new AiTextContent(text)]));
    }

    private static async IAsyncEnumerable<AiStreamEvent> Events(AiStreamEvent[] events, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (AiStreamEvent streamEvent in events)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return streamEvent;
        }
    }

    private static async IAsyncEnumerable<AiStreamEvent> Throwing(AiStreamEvent[] events, AiModelException exception, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (AiStreamEvent streamEvent in events)
        {
            await Task.Yield();
            yield return streamEvent;
        }

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        throw exception;
    }

    private static async IAsyncEnumerable<AiStreamEvent> Stalling(AiStreamEvent[] events, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (AiStreamEvent streamEvent in events)
        {
            await Task.Yield();
            yield return streamEvent;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        yield break;
    }

    private static async IAsyncEnumerable<AiStreamEvent> GatedReply(TaskCompletionSource gate, TaskCompletionSource? started, string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        started?.TrySetResult();
        await gate.Task.WaitAsync(cancellationToken);
        yield return new AiTextDelta(text);
        yield return new AiUsageReported(new AiUsage(10, 5));
        yield return new AiResponseCompleted(AiFinishReason.EndTurn, new AiMessage(AiRole.Assistant, [new AiTextContent(text)]));
    }
}
