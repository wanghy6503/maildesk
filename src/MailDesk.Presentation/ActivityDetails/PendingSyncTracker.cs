using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 待同步圖示的延遲：一個討論串第一次被看到帶有還沒送出的變更之後，要再經過 <see cref="Delay"/> 才顯示圖示。
/// 連線正常時操作幾乎立刻送出，圖示因此不會閃一下就消失。
/// </summary>
/// <remarks>
/// 計時以討論串為單位記在這裡，不是記在列上：列被回收或重建時計時不會重新開始。
/// 變更送出之後再出現新的變更時重新計時。只能在介面執行緒上呼叫。
/// </remarks>
public sealed class PendingSyncTracker : IDisposable
{
    /// <summary>變更建立之後要經過多久才顯示待同步的圖示。</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<ThreadId, DateTimeOffset> _since = [];
    private ITimer? _timer;
    private bool _disposed;

    /// <param name="timeProvider">時間與計時器的來源。</param>
    /// <param name="uiContext">計時器到期的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    public PendingSyncTracker(TimeProvider timeProvider, SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(uiContext);
        _time = timeProvider;
        _ui = uiContext;
    }

    /// <summary>有討論串的延遲到期，呼叫端要重新判斷（已在介面執行緒上）。</summary>
    public event EventHandler? Elapsed;

    /// <summary>
    /// 現在是否顯示這個討論串的待同步圖示。還沒到期時排定一次到期的通知，到期後呼叫端再問一次就會得到真。
    /// </summary>
    /// <param name="thread">討論串。</param>
    /// <param name="isPendingSync">它現在有沒有還沒送出的變更。</param>
    public bool IsVisible(ThreadId thread, bool isPendingSync)
    {
        if (!isPendingSync)
        {
            _since.Remove(thread);
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (!_since.TryGetValue(thread, out DateTimeOffset since))
        {
            since = now;
            _since[thread] = now;
        }

        TimeSpan waited = now - since;
        if (waited >= Delay)
        {
            return true;
        }

        Schedule(Delay - waited);
        return false;
    }

    /// <summary>忘掉不在這些討論串中的計時；清單換了檢視時呼叫，記住的時間才不會無限增加。</summary>
    public void Retain(IReadOnlyCollection<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        foreach (ThreadId gone in _since.Keys.Where(thread => !threads.Contains(thread)).ToArray())
        {
            _since.Remove(gone);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        _since.Clear();
    }

    /// <summary>
    /// 排定一次到期的通知。同時只有一個計時器：它到期時每個還在等待的討論串都會被重新判斷，
    /// 還沒到期的會再排一次，所以不需要為每個討論串各留一個計時器。
    /// </summary>
    private void Schedule(TimeSpan after)
    {
        if (_disposed || _timer is not null)
        {
            return;
        }

        _timer = _time.CreateTimer(_ => _ui.Post(_ => Fire(), null), null, after, Timeout.InfiniteTimeSpan);
    }

    private void Fire()
    {
        if (_disposed)
        {
            return;
        }

        _timer?.Dispose();
        _timer = null;
        Elapsed?.Invoke(this, EventArgs.Empty);
    }
}
