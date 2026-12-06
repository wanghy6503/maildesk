using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 模型呼叫的佇列與並行上限。每個遠端供應者一條通道：互動與背景各有自己的上限；全部本機供應者共用一條通道，
/// 互動與背景合計一個（本機的模型共用這台電腦的運算資源）。互動優先：通道中有互動的呼叫在等待時，背景的呼叫不開始；
/// 同一級之內先到先執行。名額以一次模型呼叫為單位（重試前的等待期間釋放名額）。
/// </summary>
internal sealed class AiScheduler
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Lane> _lanes = new(StringComparer.Ordinal);
    private readonly AiGatewayOptions _options;

    public AiScheduler(AiGatewayOptions options)
    {
        _options = options;
    }

    /// <summary>通道的鍵：本機供應者共用一條，遠端的每個供應者一條。</summary>
    public static string LaneOf(AiProviderId provider, bool isLocal) => isLocal ? "local" : "remote:" + provider.Value;

    /// <summary>等待名額。取消時離開佇列並擲出 <see cref="OperationCanceledException"/>；釋放傳回值即歸還名額。</summary>
    public Task<IDisposable> AcquireAsync(string lane, bool isLocal, AiPriority priority, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (_gate)
        {
            Lane state = LaneFor(lane, isLocal);
            if (state.CanStart(priority))
            {
                state.Start(priority);
                return Task.FromResult<IDisposable>(new Slot(this, state, priority));
            }

            waiter = new Waiter(priority);
            (priority == AiPriority.Interactive ? state.Interactive : state.Background).AddLast(waiter.Node);
            waiter.Lane = state;
        }

        if (cancellationToken.CanBeCanceled)
        {
            waiter.Registration = cancellationToken.Register(() => Abandon(waiter, cancellationToken));
        }

        return waiter.Completion.Task;
    }

    /// <summary>通道中等待的呼叫數（測試與診斷使用）。</summary>
    public int Waiting(string lane)
    {
        lock (_gate)
        {
            return _lanes.TryGetValue(lane, out Lane? state) ? state.Interactive.Count + state.Background.Count : 0;
        }
    }

    private Lane LaneFor(string key, bool isLocal)
    {
        if (!_lanes.TryGetValue(key, out Lane? lane))
        {
            lane = isLocal
                ? new Lane(_options.LocalConcurrency, _options.LocalConcurrency, total: _options.LocalConcurrency)
                : new Lane(_options.RemoteInteractiveConcurrency, _options.RemoteBackgroundConcurrency, total: int.MaxValue);
            _lanes.Add(key, lane);
        }

        return lane;
    }

    private void Abandon(Waiter waiter, CancellationToken cancellationToken)
    {
        List<Waiter> granted;
        lock (_gate)
        {
            if (waiter.Node.List is null)
            {
                // 已經取得名額：由取得的一方在之後檢查取消並歸還
                return;
            }

            waiter.Node.List.Remove(waiter.Node);

            // 離開的可能是唯一等待的互動呼叫，等待中的背景呼叫因此可以開始
            granted = Pump(waiter.Lane!);
        }

        waiter.Completion.TrySetCanceled(cancellationToken);
        Grant(waiter.Lane!, granted);
    }

    private void Release(Lane lane, AiPriority priority)
    {
        List<Waiter> granted;
        lock (_gate)
        {
            lane.Finish(priority);
            granted = Pump(lane);
        }

        Grant(lane, granted);
    }

    private void Grant(Lane lane, List<Waiter> granted)
    {
        foreach (Waiter waiter in granted)
        {
            waiter.Registration.Dispose();
            waiter.Completion.TrySetResult(new Slot(this, lane, waiter.Priority));
        }
    }

    /// <summary>在鎖中依優先級發出可以開始的名額；傳回的等待者在鎖外完成。</summary>
    private static List<Waiter> Pump(Lane lane)
    {
        var granted = new List<Waiter>();
        while (lane.Interactive.First is { } interactive && lane.CanStart(AiPriority.Interactive))
        {
            lane.Interactive.RemoveFirst();
            lane.Start(AiPriority.Interactive);
            granted.Add(interactive.Value);
        }

        while (lane.Interactive.Count == 0 && lane.Background.First is { } background && lane.CanStart(AiPriority.Background))
        {
            lane.Background.RemoveFirst();
            lane.Start(AiPriority.Background);
            granted.Add(background.Value);
        }

        return granted;
    }

    private sealed class Lane(int interactiveLimit, int backgroundLimit, int total)
    {
        private int _interactive;
        private int _background;

        public LinkedList<Waiter> Interactive { get; } = new();

        public LinkedList<Waiter> Background { get; } = new();

        public bool CanStart(AiPriority priority)
        {
            if (_interactive + _background >= total)
            {
                return false;
            }

            return priority == AiPriority.Interactive
                ? _interactive < interactiveLimit
                : Interactive.Count == 0 && _background < backgroundLimit;
        }

        public void Start(AiPriority priority)
        {
            if (priority == AiPriority.Interactive)
            {
                _interactive++;
            }
            else
            {
                _background++;
            }
        }

        public void Finish(AiPriority priority)
        {
            if (priority == AiPriority.Interactive)
            {
                _interactive--;
            }
            else
            {
                _background--;
            }
        }
    }

    private sealed class Waiter
    {
        public Waiter(AiPriority priority)
        {
            Priority = priority;
            Node = new LinkedListNode<Waiter>(this);
        }

        public AiPriority Priority { get; }

        public LinkedListNode<Waiter> Node { get; }

        public Lane? Lane { get; set; }

        public CancellationTokenRegistration Registration { get; set; }

        public TaskCompletionSource<IDisposable> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Slot(AiScheduler owner, Lane lane, AiPriority priority) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.Release(lane, priority);
            }
        }
    }
}
