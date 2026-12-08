using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 產品中唯一的寫入路徑：一條專用的執行緒持有唯一的寫入連線，依優先級與提交順序逐一執行寫入請求，
/// 每個請求一個交易；有變更的提交依序發布變更集。
/// </summary>
/// <remarks>
/// 佇列清空時，若距上次嘗試已滿檢查點間隔，就執行截斷式檢查點把 WAL 檔縮回零：持續有讀取時
/// WAL 無法從頭重用，只能一直往後長，被動檢查點也不會縮小檔案。
/// </remarks>
public sealed partial class StorageWriter : IStorageWriter, IChangeSetFeed, IDisposable
{
    /// <summary>兩次檢查點嘗試之間的最短間隔。</summary>
    public static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(5);

    private readonly StorageConnectionFactory _connections;
    private readonly ITransactionParticipant[] _participants;
    private readonly TimeProvider _time;
    private readonly ILogger<StorageWriter> _logger;
    private readonly Thread _thread;
    private readonly ITimer _checkpointTimer;

    // 佇列、關閉旗標與檢查點的排程都受 _gate 保護；寫入者執行緒以 Monitor.Wait 等待新的請求
    private readonly object _gate = new();
    private readonly Queue<WriteRequest>[] _queues = [new(), new(), new()];
    private bool _disposing;

    // 訂閱以整個陣列替換，發布時取得的快照不受同時的訂閱與取消影響
    private readonly Lock _subscriptionGate = new();
    private Subscription[] _subscriptions = [];

    // 以下只在寫入者執行緒上存取（建構時除外）
    private SqliteConnection? _connection;
    private long _sequence;
    private long _lastCheckpointAttempt;

    // 有提交之後到下一次成功截斷之前為真；啟動時為真，以截斷上次執行留下的 WAL
    private bool _checkpointPending = true;

    /// <summary>開啟寫入連線並啟動寫入者執行緒。資料庫必須已經移轉到最新版本。</summary>
    /// <param name="connections">連線工廠。</param>
    /// <param name="participants">交易參與者，依這個順序在每次提交之前被呼叫。</param>
    /// <param name="timeProvider">檢查點間隔的時間來源。</param>
    /// <param name="logger">日誌；只記錄失敗與檢查點的結果，不記錄任何資料內容。</param>
    public StorageWriter(
        StorageConnectionFactory connections,
        IEnumerable<ITransactionParticipant> participants,
        TimeProvider timeProvider,
        ILogger<StorageWriter> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _connections = connections;
        _participants = [.. participants];
        _time = timeProvider;
        _logger = logger;
        _connection = connections.OpenWriteConnection();
        _lastCheckpointAttempt = timeProvider.GetTimestamp();
        _checkpointTimer = timeProvider.CreateTimer(static state => ((StorageWriter)state!).Wake(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // 前景執行緒會讓忘了釋放寫入者的程序無法結束；釋放時仍會把已排入的請求執行完畢
        _thread = new Thread(Run) { IsBackground = true, Name = "MailDesk storage writer" };
        _thread.Start();
    }

    public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)priority, (uint)WritePriority.Background, nameof(priority));
        ArgumentNullException.ThrowIfNull(work);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        var request = new WriteRequest<T>(priority, origin, work, cancellationToken);
        lock (_gate)
        {
            if (_disposing)
            {
                return Task.FromException<T>(new ObjectDisposedException(nameof(StorageWriter)));
            }

            // 在排入之前登錄，寫入者取出請求時一定看得到這個登錄並能解除它；
            // 期間已被取消的請求仍然排入，寫入者取出時略過
            request.RegisterCancellation();
            _queues[(int)priority].Enqueue(request);
            Monitor.Pulse(_gate);
        }

        return request.Task;
    }

    /// <summary>目前仍然有效的訂閱數；長時間執行的量測以它確認訂閱沒有持續累積。</summary>
    public int SubscriptionCount
    {
        get
        {
            lock (_subscriptionGate)
            {
                return _subscriptions.Length;
            }
        }
    }

    public IDisposable Subscribe(Action<ChangeSet> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(this, handler);
        lock (_subscriptionGate)
        {
            _subscriptions = [.. _subscriptions, subscription];
        }

        return subscription;
    }

    /// <summary>
    /// 拒絕之後的新請求，等已排入的請求全部執行完畢後關閉寫入連線。在寫入者執行緒上呼叫時
    /// （例如由寫入工作或處理常式）不等待，關閉在目前的請求之後進行。
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposing)
            {
                return;
            }

            _disposing = true;
            Monitor.Pulse(_gate);
        }

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    private void Run()
    {
        while (true)
        {
            WriteRequest? request;
            bool stop;
            lock (_gate)
            {
                while (true)
                {
                    // 結束與否在鎖內決定：佇列已空而且已開始釋放，之後不會再有請求排入
                    request = Dequeue();
                    stop = request is null && _disposing;
                    if (request is not null || stop || CheckpointIsDue())
                    {
                        break;
                    }

                    Monitor.Wait(_gate);
                }
            }

            if (request is not null)
            {
                Execute(request);
            }
            else if (stop)
            {
                break;
            }
            else
            {
                Checkpoint();
            }
        }

        _checkpointTimer.Dispose();
        DiscardConnection();
    }

    /// <summary>先取最高優先級的請求，同一優先級依提交的順序。</summary>
    private WriteRequest? Dequeue()
    {
        foreach (Queue<WriteRequest> queue in _queues)
        {
            if (queue.TryDequeue(out WriteRequest? request))
            {
                return request;
            }
        }

        return null;
    }

    /// <summary>佇列已空時判斷是否該執行檢查點；還不到時間就排定計時器在到期時喚醒寫入者。</summary>
    private bool CheckpointIsDue()
    {
        if (!_checkpointPending)
        {
            return false;
        }

        TimeSpan remaining = CheckpointInterval - _time.GetElapsedTime(_lastCheckpointAttempt);
        if (remaining <= TimeSpan.Zero)
        {
            return true;
        }

        _checkpointTimer.Change(remaining, Timeout.InfiniteTimeSpan);
        return false;
    }

    private void Wake()
    {
        lock (_gate)
        {
            Monitor.Pulse(_gate);
        }
    }

#pragma warning disable CA1031 // 寫入工作、交易參與者與連線的任何例外都要交給呼叫端，寫入者執行緒不能因此結束
    private void Execute(WriteRequest request)
    {
        if (!request.TryStart())
        {
            return;
        }

        SqliteConnection connection;
        try
        {
            connection = _connection ??= _connections.OpenWriteConnection();
        }
        catch (Exception exception)
        {
            request.Fail(exception);
            return;
        }

        SqliteTransaction? sqliteTransaction = null;
        WriteTransaction transaction;
        try
        {
            // 以 BEGIN IMMEDIATE 開始：一開始就取得寫入鎖定，交易中途不會因為升級鎖定而失敗
            sqliteTransaction = connection.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            transaction = new WriteTransaction(request.Priority, request.Origin, connection, sqliteTransaction);
            request.Run(transaction);
            foreach (ITransactionParticipant participant in _participants)
            {
                participant.BeforeCommit(transaction);
            }

            sqliteTransaction.Commit();
        }
        catch (Exception exception)
        {
            RollBack(connection, sqliteTransaction);
            request.Fail(exception);
            return;
        }

        sqliteTransaction.Dispose();
        _checkpointPending = true;
        if (!transaction.Changes.IsEmpty)
        {
            Publish(transaction.Changes.Build(++_sequence, request.Origin));
        }

        request.Complete();
    }

    /// <summary>
    /// 回復失敗的交易。回復本身失敗，或連線已不在可用的狀態（例如工作關閉了連線）時，
    /// 丟棄這條連線並重新開啟，之後的請求不受影響。
    /// </summary>
    private void RollBack(SqliteConnection connection, SqliteTransaction? transaction)
    {
        try
        {
            transaction?.Rollback();
            transaction?.Dispose();
            if (connection.State == ConnectionState.Open)
            {
                return;
            }
        }
        catch (Exception exception)
        {
            RollbackFailed(_logger, exception);
        }

        DiscardConnection();
        try
        {
            _connection = _connections.OpenWriteConnection();
        }
        catch (Exception exception)
        {
            // 下一個請求會再嘗試開啟，失敗時把例外交給該請求的呼叫端
            ReopenFailed(_logger, exception);
        }
    }

    private void DiscardConnection()
    {
        SqliteConnection? connection = _connection;
        _connection = null;
        try
        {
            connection?.Dispose();
        }
        catch (Exception exception)
        {
            CloseFailed(_logger, exception);
        }
    }

    private void Publish(ChangeSet changeSet)
    {
        foreach (Subscription subscription in Volatile.Read(ref _subscriptions))
        {
            if (!subscription.IsActive)
            {
                continue;
            }

            try
            {
                subscription.Handler(changeSet);
            }
            catch (Exception exception)
            {
                HandlerFailed(_logger, changeSet.Sequence, exception);
            }
        }
    }

    /// <summary>
    /// 截斷式檢查點。有讀取交易仍在使用較舊的快照時無法完成；這時不等待讀取結束（暫時把等待鎖定的上限設為零），
    /// 間隔之後再試。
    /// </summary>
    private void Checkpoint()
    {
        _lastCheckpointAttempt = _time.GetTimestamp();
        try
        {
            SqliteConnection connection = _connection ??= _connections.OpenWriteConnection();
            StorageConnectionFactory.SetBusyTimeout(connection, TimeSpan.Zero);
            try
            {
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                using SqliteDataReader reader = command.ExecuteReader();
                reader.Read();
                bool busy = reader.GetInt64(0) != 0;
                long frames = reader.GetInt64(1);
                if (busy)
                {
                    CheckpointBusy(_logger);
                }
                else
                {
                    _checkpointPending = false;
                    CheckpointCompleted(_logger, frames);
                }
            }
            finally
            {
                StorageConnectionFactory.SetBusyTimeout(connection, StorageConnectionFactory.BusyTimeout);
            }
        }
        catch (Exception exception)
        {
            CheckpointFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    private void Unsubscribe(Subscription subscription)
    {
        lock (_subscriptionGate)
        {
            _subscriptions = [.. _subscriptions.Where(existing => existing != subscription)];
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A change set handler failed while handling change set {Sequence}; the handler was skipped")]
    private static partial void HandlerFailed(ILogger logger, long sequence, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rolling back a failed write transaction failed; the write connection will be reopened")]
    private static partial void RollbackFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The write connection could not be reopened; the next write request will try again")]
    private static partial void ReopenFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing the write connection failed")]
    private static partial void CloseFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "WAL checkpoint postponed: a read transaction still uses an older snapshot")]
    private static partial void CheckpointBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "WAL checkpoint truncated the log after {Frames} frames")]
    private static partial void CheckpointCompleted(ILogger logger, long frames);

    [LoggerMessage(Level = LogLevel.Warning, Message = "WAL checkpoint failed; it will be retried")]
    private static partial void CheckpointFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 一個排入佇列的請求。開始執行與取消以狀態的單次轉換互斥：取消只在尚未開始時生效，
    /// 開始之後一律執行到底。
    /// </summary>
    private abstract class WriteRequest(WritePriority priority, ChangeOrigin origin, CancellationToken cancellationToken)
    {
        private const int Queued = 0;
        private const int Started = 1;
        private const int Canceled = 2;

        private int _state;
        private CancellationTokenRegistration _registration;

        public WritePriority Priority { get; } = priority;

        public ChangeOrigin Origin { get; } = origin;

        public void RegisterCancellation()
        {
            if (cancellationToken.CanBeCanceled)
            {
                _registration = cancellationToken.Register(static state => ((WriteRequest)state!).Cancel(), this);
            }
        }

        /// <summary>標記為已開始；已被取消時傳回否，請求不執行。</summary>
        public bool TryStart()
        {
            bool started = Interlocked.CompareExchange(ref _state, Started, Queued) == Queued;
            _registration.Dispose();
            return started;
        }

        public abstract void Run(IWriteTransaction transaction);

        public abstract void Complete();

        public abstract void Fail(Exception exception);

        protected abstract void SetCanceled(CancellationToken token);

        private void Cancel()
        {
            if (Interlocked.CompareExchange(ref _state, Canceled, Queued) == Queued)
            {
                SetCanceled(cancellationToken);
            }
        }
    }

    private sealed class WriteRequest<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken)
        : WriteRequest(priority, origin, cancellationToken)
    {
        // 呼叫端的接續動作不得在寫入者執行緒上執行，否則會佔住寫入者
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private T? _result;

        public Task<T> Task => _completion.Task;

        public override void Run(IWriteTransaction transaction) => _result = work(transaction);

        public override void Complete() => _completion.TrySetResult(_result!);

        public override void Fail(Exception exception) => _completion.TrySetException(exception);

        protected override void SetCanceled(CancellationToken token) => _completion.TrySetCanceled(token);
    }

    private sealed class WriteTransaction(WritePriority priority, ChangeOrigin origin, SqliteConnection connection, SqliteTransaction transaction)
        : IWriteTransaction
    {
        private readonly Dictionary<Type, object> _state = [];

        public WritePriority Priority { get; } = priority;

        public ChangeOrigin Origin { get; } = origin;

        public SqliteConnection Connection { get; } = connection;

        public SqliteTransaction Transaction { get; } = transaction;

        public ChangeSetBuilder Changes { get; } = new();

        public T State<T>() where T : class, new()
        {
            if (!_state.TryGetValue(typeof(T), out object? value))
            {
                value = new T();
                _state[typeof(T)] = value;
            }

            return (T)value;
        }
    }

    /// <summary>
    /// 一個訂閱。取消之後不再開始新的呼叫；取消時若處理常式正在另一條執行緒上執行，不等待它結束，
    /// 所以處理常式可以在自己的呼叫中取消訂閱。
    /// </summary>
    private sealed class Subscription(StorageWriter owner, Action<ChangeSet> handler) : IDisposable
    {
        private volatile bool _active = true;

        public Action<ChangeSet> Handler { get; } = handler;

        public bool IsActive => _active;

        public void Dispose()
        {
            if (_active)
            {
                _active = false;
                owner.Unsubscribe(this);
            }
        }
    }
}
