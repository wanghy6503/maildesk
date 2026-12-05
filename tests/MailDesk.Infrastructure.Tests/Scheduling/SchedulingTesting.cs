using Dapper;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Scheduling;

/// <summary>
/// 排程測試的時間來源，分開牆上時鐘與計時器使用的單調時鐘：<see cref="Advance"/> 兩者一起前進並在呼叫端的執行緒上觸發到期的計時器
/// （應用程式正常執行）；<see cref="Jump"/> 只移動牆上時鐘、不觸發計時器（電腦睡眠或系統時間被改變）。只支援單次的計時器。
/// </summary>
internal sealed class SchedulerClock(DateTimeOffset start) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = start;
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>排定中（還沒到期、也沒有釋放）的計時器數。</summary>
    public int ArmedTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(timer => timer.DueAt != long.MaxValue);
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        List<Timer> due;
        lock (_gate)
        {
            _now += delta;
            _ticks += delta.Ticks;
            due = [.. _timers.Where(timer => timer.DueAt <= _ticks)];
            foreach (Timer timer in due)
            {
                timer.DueAt = long.MaxValue;
            }
        }

        foreach (Timer timer in due)
        {
            timer.Fire();
        }
    }

    public void Jump(TimeSpan delta)
    {
        lock (_gate)
        {
            _now += delta;
        }
    }

    private sealed class Timer(SchedulerClock owner, TimerCallback callback, object? state) : ITimer
    {
        public long DueAt { get; set; } = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
            {
                throw new NotSupportedException("Periodic timers are not supported.");
            }

            lock (owner._gate)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                if (!owner._timers.Contains(this))
                {
                    owner._timers.Add(this);
                }
            }

            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// 記錄每一次呼叫的處理常式。<see cref="OnCall"/> 在排程服務的交易中執行，可以寫入或擲出例外；
/// 每次呼叫也記下排程在那個交易中看到的狀態，證明狀態的寫入與處理常式在同一個交易。
/// </summary>
internal sealed class RecordingScheduleHandler(string kind) : IScheduleHandler
{
    private readonly Lock _gate = new();
    private readonly List<HandlerCall> _calls = [];

    public string Kind => kind;

    /// <summary>在交易中、記錄之後執行；擲出例外時交易回復。</summary>
    public Action<IWriteTransaction, long>? OnCall { get; set; }

    public IReadOnlyList<HandlerCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public void OnFired(IWriteTransaction transaction, long ownerId) => Record(transaction, "fired", ownerId);

    public void OnMissed(IWriteTransaction transaction, long ownerId) => Record(transaction, "missed", ownerId);

    private void Record(IWriteTransaction transaction, string call, long ownerId)
    {
        string seen = transaction.Connection.ExecuteScalar<string>(
            "SELECT group_concat(state) FROM schedule WHERE kind = @kind AND owner_id = @owner",
            new { kind, owner = ownerId },
            transaction.Transaction)!;
        lock (_gate)
        {
            _calls.Add(new HandlerCall(call, ownerId, seen));
        }

        OnCall?.Invoke(transaction, ownerId);
    }
}

/// <param name="Call"><c>fired</c> 或 <c>missed</c>。</param>
/// <param name="Owner">擁有者的識別碼。</param>
/// <param name="SeenState">處理常式在交易中看到的這個擁有者的排程狀態。</param>
internal sealed record HandlerCall(string Call, long Owner, string SeenState);

/// <summary>
/// 排程的測試環境：暫存目錄中的郵件資料庫（所有移轉）、產品的寫入者與讀取端、排程的寫入與讀取，
/// 以及以 <see cref="SchedulerClock"/> 計時的排程服務（由測試以指定的處理常式建立）。
/// </summary>
internal sealed class SchedulingFixture : IDisposable
{
    public const string Kind = "test";

    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private ScheduleService? _service;

    public SchedulingFixture()
    {
        Writer = _scratch.Writer();
        Reader = _scratch.Reader();
        Store = new ScheduleStore(Writer, Clock);
        Schedules = new StorageScheduleReader(Reader);
    }

    public SchedulerClock Clock { get; } = new(Start);

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public ScheduleStore Store { get; }

    public StorageScheduleReader Schedules { get; }

    public RecordingLogger<ScheduleService> Log { get; } = new();

    public RecordingScheduleHandler Handler { get; } = new(Kind);

    public ScheduleService Service => _service ?? throw new InvalidOperationException("The test has not created the service.");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>建立排程服務（還沒有啟動）；沒有指定處理常式時使用 <see cref="Handler"/>。</summary>
    public ScheduleService CreateService(params IScheduleHandler[] handlers)
    {
        _service = new ScheduleService(Writer, Store, handlers.Length == 0 ? [Handler] : handlers, Clock, Log);
        return _service;
    }

    /// <summary>建立並啟動排程服務，等第一次評估完成。</summary>
    public async Task StartAsync(params IScheduleHandler[] handlers)
    {
        await CreateService(handlers).StartAsync(Token);
        await IdleAsync();
    }

    /// <summary>以 <see cref="Store"/> 建立一個在現在之後 <paramref name="dueIn"/> 到期的排程，等服務的評估完成。</summary>
    public async Task<long> CreateAsync(long owner, TimeSpan dueIn, string kind = Kind)
    {
        long id = await Store.CreateAsync(kind, owner, Clock.GetUtcNow() + dueIn, Token);
        await IdleAsync();
        return id;
    }

    /// <summary>不經 <see cref="Store"/>、直接以 SQL 插入一個排程（不會通知服務），模擬別人直接寫入。</summary>
    public Task<long> InsertAsync(long owner, DateTimeOffset dueAt, string kind = Kind) =>
        Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.ExecuteScalar<long>(
                "INSERT INTO schedule (kind, owner_id, due_at, created_at) VALUES (@kind, @owner, @due, @now) RETURNING id",
                new { kind, owner, due = dueAt.ToUnixTimeMilliseconds(), now = Clock.GetUtcNow().ToUnixTimeMilliseconds() },
                t.Transaction),
            Token);

    /// <summary>等服務沒有進行中的評估（服務還沒有建立時立即完成）。</summary>
    public Task IdleAsync() =>
        _service is null ? Task.CompletedTask : _service.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);

    /// <summary>時間正常前進（計時器會到期），等之後的評估完成。</summary>
    public Task AdvanceAsync(TimeSpan by)
    {
        Clock.Advance(by);
        return IdleAsync();
    }

    /// <summary>排程的狀態與處理的時間。</summary>
    public Task<(string State, long? FiredAt, long DueAt)> RowAsync(long schedule) =>
        Reader.ReadAsync(
            (connection, transaction) => connection.QuerySingle<(string, long?, long)>(
                "SELECT state, fired_at, due_at FROM schedule WHERE id = @id",
                new { id = schedule },
                transaction),
            Token);

    public Task<string> StateAsync(long schedule) =>
        Reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<string>("SELECT state FROM schedule WHERE id = @id", new { id = schedule }, transaction)!,
            Token);

    public Task<long> CountAsync(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<long>(sql, parameters, transaction), Token);

    public static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    public void Dispose()
    {
        _service?.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }
}
