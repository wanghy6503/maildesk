using System.Runtime.CompilerServices;
using System.Threading.Channels;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 單次呼叫的工作階段。每次呼叫在背景執行 <see cref="AiCallExecutor"/>，事件經由通道交給呼叫端；
/// 呼叫端停止讀取或取消時停止呼叫，並等它記錄完用量、歸還名額之後才結束。
/// </summary>
internal sealed class AiCallSession : IAiCallSession
{
    private readonly AiCallExecutor _executor;
    private readonly AiCallTarget _target;
    private readonly AiConsentAllowance? _allowance;
    private readonly Lock _gate = new();
    private AiUsageTotals _usage = AiUsageTotals.Zero;

    public AiCallSession(AiCallExecutor executor, AiCallTarget target, AiConsentAllowance? allowance, AiEndpointDescription endpoint)
    {
        _executor = executor;
        _target = target;
        _allowance = allowance;
        Endpoint = endpoint;
    }

    public AiEndpointDescription Endpoint { get; }

    public AiUsageTotals Usage
    {
        get
        {
            lock (_gate)
            {
                return _usage;
            }
        }
    }

    public async IAsyncEnumerable<AiStreamEvent> CallAsync(AiModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Tools.Count > 0 && !_target.Profile.Capabilities.HasFlag(AiModelCapabilities.ToolUse))
        {
            throw new AiGatewayException(new AiFailure(AiFailureReason.CapabilityMissing) { MissingCapabilities = AiModelCapabilities.ToolUse });
        }

        Channel<AiStreamEvent> channel = Channel.CreateUnbounded<AiStreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var observer = new Observer(this, channel.Writer);
        Task<AiCallOutcome> call = RunAsync(request, observer, channel.Writer, stop.Token);
        try
        {
            await foreach (AiStreamEvent streamEvent in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return streamEvent;
            }

            AiCallOutcome outcome = await call.ConfigureAwait(false);
            if (outcome.Completion is null && outcome.Failure is { } failure)
            {
                throw new AiGatewayException(failure, outcome.HadOutput);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await call.ConfigureAwait(false);
            }
#pragma warning disable CA1031 // 呼叫端已經離開或已經收到例外；這裡只等呼叫結束（用量記錄、名額歸還）
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private async Task<AiCallOutcome> RunAsync(AiModelRequest request, Observer observer, ChannelWriter<AiStreamEvent> writer, CancellationToken cancellationToken)
    {
        try
        {
            return await _executor
                .ExecuteAsync(_target, _allowance, requireConsent: true, request, _target.Profile.MaxOutputTokens, observer, allowRetry: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private sealed class Observer(AiCallSession owner, ChannelWriter<AiStreamEvent> writer) : IAiCallObserver
    {
        public ValueTask OnSendingAsync() => ValueTask.CompletedTask;

        public void OnEvent(AiStreamEvent streamEvent) => writer.TryWrite(streamEvent);

        public void OnCharged(AiCallCharge charge)
        {
            lock (owner._gate)
            {
                owner._usage = owner._usage.Add(charge.Totals);
            }
        }
    }
}
