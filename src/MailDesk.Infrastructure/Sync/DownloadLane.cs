using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>一個排隊中的下載工作；結果交給排入它的呼叫端。</summary>
internal abstract class DownloadWork
{
    protected DownloadWork(DownloadPriority priority, long sequence, CancellationToken cancellationToken)
    {
        Priority = priority;
        Sequence = sequence;
        CancellationToken = cancellationToken;
    }

    public DownloadPriority Priority { get; }

    /// <summary>排入的順序；同一優先級依它執行。</summary>
    public long Sequence { get; }

    /// <summary>呼叫端的取消。</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>在 <paramref name="session"/> 上執行；不擲出例外，結果或例外都交給呼叫端。</summary>
    /// <param name="session">執行的連線。</param>
    /// <param name="abort">結束應用程式時中斷進行中的命令。</param>
    public abstract Task RunAsync(ImapSession session, CancellationToken abort);

    /// <summary>不執行，以 <paramref name="exception"/> 結束。</summary>
    public abstract void Fail(Exception exception);

    /// <summary>不執行，以取消結束。</summary>
    public abstract void Cancel();
}

/// <summary>傳回 <typeparamref name="T"/> 的下載工作。</summary>
internal sealed class DownloadWork<T>(DownloadPriority priority, long sequence, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    : DownloadWork(priority, sequence, cancellationToken)
{
    private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<T> Task => _completion.Task;

    public override async Task RunAsync(ImapSession session, CancellationToken abort)
    {
        if (CancellationToken.IsCancellationRequested)
        {
            _completion.TrySetCanceled(CancellationToken);
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, abort);
        try
        {
            _completion.TrySetResult(await work(session, linked.Token));
        }
        catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested)
        {
            _completion.TrySetCanceled(CancellationToken);
        }
#pragma warning disable CA1031 // 工作的任何例外都原樣交給排入它的呼叫端
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _completion.TrySetException(exception);
        }
    }

    public override void Fail(Exception exception) => _completion.TrySetException(exception);

    public override void Cancel() => _completion.TrySetCanceled(CancellationToken.IsCancellationRequested ? CancellationToken : new CancellationToken(true));
}

/// <summary>
/// 下載連線與它的佇列：依優先級（同一優先級依排入的順序）一次執行一個下載工作；連線需要時建立、閒置 5 分鐘後關閉。
/// 伺服器因連線數上限拒絕下載連線時，之後的工作改交給同步執行者在命令連線上執行，直到命令連線重新建立。
/// </summary>
internal sealed partial class DownloadLane : IAsyncDisposable
{
    /// <summary>下載連線閒置這麼久就關閉。</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    private readonly long _account;
    private readonly Func<Core.Accounts.AccountConnectionSettings?> _settings;
    private readonly IImapSessionFactory _sessions;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Action<DownloadWork> _runOnCommand;
    private readonly Lock _gate = new();
    private readonly List<DownloadWork> _queue = [];
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _signal = NewSignal();
    private Task? _loop;
    private long _sequence;
    private bool _onCommandConnection;
    private bool _closeRequested;
    private bool _disposed;
    private ImapSession? _session;

    /// <param name="account">帳號的代碼，只用於日誌。</param>
    /// <param name="settings">目前的連線設定；同步執行者還沒有可用的設定時為 <see langword="null"/>。</param>
    /// <param name="sessions">建立連線。</param>
    /// <param name="time">閒置的計時。</param>
    /// <param name="logger">日誌。</param>
    /// <param name="runOnCommand">把工作交給同步執行者在命令連線上執行。</param>
    public DownloadLane(long account, Func<Core.Accounts.AccountConnectionSettings?> settings, IImapSessionFactory sessions, TimeProvider time, ILogger logger, Action<DownloadWork> runOnCommand)
    {
        _account = account;
        _settings = settings;
        _sessions = sessions;
        _time = time;
        _logger = logger;
        _runOnCommand = runOnCommand;
    }

    /// <summary>排入一個下載工作。</summary>
    public Task<T> EnqueueAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var item = new DownloadWork<T>(priority, Interlocked.Increment(ref _sequence), work, cancellationToken);
        bool onCommand;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            onCommand = _onCommandConnection;
            if (!onCommand)
            {
                _queue.Add(item);
                _loop ??= Task.Run(RunAsync, CancellationToken.None);
                _signal.TrySetResult();
            }
        }

        if (onCommand)
        {
            _runOnCommand(item);
        }

        return item.Task;
    }

    /// <summary>命令連線重新建立了：再試一次建立下載連線。</summary>
    public void RetryDedicatedConnection()
    {
        lock (_gate)
        {
            _onCommandConnection = false;
        }
    }

    /// <summary>連線設定改變或連線可能已失效：關閉目前的下載連線，下一個工作重新建立。</summary>
    public void CloseConnection()
    {
        lock (_gate)
        {
            _closeRequested = true;
            _signal.TrySetResult();
        }
    }

    /// <summary>停止：排隊中的工作以取消結束，進行中的工作的命令被中斷，連線在 2 秒內登出。</summary>
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            loop = _loop;
            _signal.TrySetResult();
        }

        await _stop.CancelAsync();
        if (loop is not null)
        {
            await loop;
        }

        await CloseSessionAsync();
        foreach (DownloadWork item in TakeAll())
        {
            item.Cancel();
        }

        _stop.Dispose();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task RunAsync()
    {
        CancellationToken stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            (DownloadWork? item, bool close, Task signal) = Next();
            if (close)
            {
                await CloseSessionAsync();
            }

            if (item is null)
            {
                await WaitAsync(signal, stop);
                continue;
            }

            if (Volatile.Read(ref _onCommandConnection))
            {
                _runOnCommand(item);
                continue;
            }

            if (_session is not { IsConnected: true })
            {
                await CloseSessionAsync();
                if (!await ConnectAsync(item, stop))
                {
                    continue;
                }
            }

            await item.RunAsync(_session!, stop);
            if (!_session!.IsConnected)
            {
                await CloseSessionAsync();
            }
        }
    }

    /// <summary>建立下載連線；無法建立時處理掉這個工作並傳回 <see langword="false"/>。</summary>
    private async Task<bool> ConnectAsync(DownloadWork item, CancellationToken stop)
    {
        if (_settings() is not { } settings)
        {
            item.Fail(new MailErrorException(new MailError(MailErrorReason.Unreachable, "DOWNLOAD account not connected")));
            return false;
        }

        try
        {
            _session = await _sessions.ConnectAsync(settings, ImapConnectionPurpose.Download, stop);
            return true;
        }
        catch (MailErrorException exception) when (exception.Error.Reason == MailErrorReason.TooManyConnections)
        {
            // 連線數上限不是帳號的錯誤：之後的下載都改在命令連線上進行
            DedicatedConnectionRefused(_logger, _account);
            lock (_gate)
            {
                _onCommandConnection = true;
            }

            _runOnCommand(item);
            return false;
        }
        catch (MailErrorException exception)
        {
            item.Fail(exception);
            return false;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            item.Cancel();
            return false;
        }
    }

    private (DownloadWork? Item, bool Close, Task Signal) Next()
    {
        lock (_gate)
        {
            if (_signal.Task.IsCompleted)
            {
                _signal = NewSignal();
            }

            bool close = _closeRequested;
            _closeRequested = false;
            DownloadWork? next = _queue.OrderBy(w => w.Priority).ThenBy(w => w.Sequence).FirstOrDefault();
            if (next is not null)
            {
                _queue.Remove(next);
            }

            return (next, close, _signal.Task);
        }
    }

    /// <summary>等待下一個工作；連線閒置超過 <see cref="IdleTimeout"/> 時關閉它。</summary>
    private async Task WaitAsync(Task signal, CancellationToken stop)
    {
        // 每次等待都取消自己的計時，等待不會在停止之前累積
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task timeout = Task.Delay(_session is null ? Timeout.InfiniteTimeSpan : IdleTimeout, _time, wait.Token);
        Task first = await Task.WhenAny(signal, timeout);
        await wait.CancelAsync();
        if (first == timeout && timeout.IsCompletedSuccessfully)
        {
            await CloseSessionAsync();
        }
    }

    private async Task CloseSessionAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync();
        }
    }

    private List<DownloadWork> TakeAll()
    {
        lock (_gate)
        {
            List<DownloadWork> items = [.. _queue];
            _queue.Clear();
            return items;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: the server refused a download connection for its connection limit; downloads run on the command connection")]
    private static partial void DedicatedConnectionRefused(ILogger logger, long accountId);
}
