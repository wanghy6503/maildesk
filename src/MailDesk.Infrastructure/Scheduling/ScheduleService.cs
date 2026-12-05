using MailDesk.Core.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Scheduling;

/// <summary>
/// 本機排程服務（主機服務）。只為最早到期的等待中排程設一個計時器；計時器到期、排程被寫入、
/// 呼叫 <see cref="Reevaluate"/>（睡眠恢復、系統時間改變、別人直接寫入排程）時重新評估，不輪詢。
/// </summary>
/// <remarks>
/// <para>
/// 評估時每個到期的排程各用一個寫入交易：以「狀態仍是等待中」為條件改為已觸發或已錯過（現在晚於到期時間加
/// <see cref="MissedTolerance"/> 即錯過），記下處理的時間，並在同一個交易中呼叫該種類的 <see cref="IScheduleHandler"/>，
/// 所以排程的狀態與擁有者的轉換一起提交或一起回復。啟動時的第一次評估同樣適用這個規則，
/// 因此到期時間早於現在減容許範圍的等待中排程一律成為已錯過。錯過的排程不自動補做，由擁有者決定如何呈現。
/// </para>
/// <para>
/// 處理常式擲出例外時交易回復、排程維持等待中，記錄錯誤後在 <see cref="RetryDelay"/> 之後才再評估它（其他排程照常處理）。
/// 沒有登錄處理常式的種類記錄一次錯誤，在這次執行期間不再評估、維持等待中。
/// 已觸發、已錯過與已取消的排程保留 <see cref="Retention"/> 後由服務自己刪除（啟動時與之後每 <see cref="PurgeInterval"/>）。
/// </para>
/// </remarks>
public sealed partial class ScheduleService : ILocalScheduler, IHostedService, IDisposable
{
    /// <summary>到期之後仍算準時觸發的容許範圍；晚於它才被看到的排程是已錯過。</summary>
    public static readonly TimeSpan MissedTolerance = TimeSpan.FromSeconds(60);

    /// <summary>處理常式失敗或評估本身失敗之後，再評估的延遲。</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>結束的排程（已觸發、已錯過、已取消）保留的時間。</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <summary>兩次刪除結束排程之間的間隔。</summary>
    public static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(24);

    /// <summary>計時器能設定的最長延遲（約 49 天）；更遠的到期時間先在這個上限醒來，重新計算後再設定。</summary>
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>最早到期、而且不在等待重試或沒有處理常式的等待中排程。</summary>
    private const string NextSql =
        $"""
        SELECT id, kind, owner_id, due_at FROM schedule
        WHERE state = '{ScheduleSql.Pending}' AND id NOT IN (SELECT value FROM json_each(@excluded))
        ORDER BY due_at, id LIMIT 1
        """;

    private readonly IStorageWriter _writer;
    private readonly ScheduleStore _store;
    private readonly Dictionary<string, IScheduleHandler> _handlers;
    private readonly TimeProvider _time;
    private readonly ILogger<ScheduleService> _logger;
    private readonly ITimer _timer;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationToken _stoppingToken;
    private readonly Lock _gate = new();

    // 以下欄位由 _gate 保護
    private readonly Dictionary<long, DateTimeOffset> _retryAt = [];
    private readonly HashSet<long> _unhandled = [];
    private bool _started;
    private bool _stopped;
    private bool _requested;
    private bool _running;
    private TaskCompletionSource? _idle;

    /// <param name="writer">寫入者；評估與刪除都在它上面執行。</param>
    /// <param name="store">排程的寫入；它寫入排程的交易結束後重新評估。</param>
    /// <param name="handlers">各種類的擁有者。</param>
    /// <param name="timeProvider">現在的時間與計時器。</param>
    /// <param name="logger">日誌；只記錄排程與擁有者的識別碼、種類與數量。</param>
    /// <exception cref="InvalidOperationException">同一種類登錄了不只一個處理常式。</exception>
    public ScheduleService(
        IStorageWriter writer,
        ScheduleStore store,
        IEnumerable<IScheduleHandler> handlers,
        TimeProvider timeProvider,
        ILogger<ScheduleService> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _handlers = new Dictionary<string, IScheduleHandler>(StringComparer.Ordinal);
        foreach (IGrouping<string, IScheduleHandler> kind in handlers.GroupBy(handler => handler.Kind, StringComparer.Ordinal))
        {
            IScheduleHandler[] owners = [.. kind];
            if (owners.Length > 1)
            {
                throw new InvalidOperationException(
                    $"The schedule kind '{kind.Key}' has more than one handler registered: {string.Join(", ", owners.Select(owner => owner.GetType().FullName))}. Each kind must have exactly one owner.");
            }

            _handlers.Add(kind.Key, owners[0]);
        }

        _writer = writer;
        _store = store;
        _time = timeProvider;
        _logger = logger;
        _stoppingToken = _stopping.Token;
        _timer = _time.CreateTimer(static state => ((ScheduleService)state!).Request(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _store.Written += OnScheduleWritten;
    }

    /// <summary>開始：在背景執行第一次評估（處理啟動前錯過與剛到期的排程、設定計時器）與第一次刪除，不等待它們完成。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_started || _stopped)
            {
                return Task.CompletedTask;
            }

            _started = true;
        }

        Request();
        _ = Task.Run(PurgePeriodicallyAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止：取消計時器與還沒有開始的評估、刪除，立即返回。已經在寫入者上執行的交易（含其中的處理常式）照常完成；
    /// 停止之後不再評估，也不能再啟動。
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Reevaluate() => Request();

    /// <summary>
    /// 目前沒有進行中或等著進行的評估時完成；評估進行中時，在之後不再有新的評估要求而閒置時完成。
    /// 在呼叫 <see cref="Reevaluate"/>、寫入排程或計時器到期之後立即呼叫，等到的就是包含那次要求的評估。
    /// </summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            if (!_running)
            {
                return Task.CompletedTask;
            }

            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }
    }

    /// <summary>刪除處理或建立超過 <see cref="Retention"/> 的結束排程：已觸發與已錯過依處理的時間，已取消依建立的時間（取消的時間沒有記錄）。</summary>
    /// <param name="cancellationToken">在交易開始之前取消時不刪除。</param>
    /// <returns>刪除的排程數。</returns>
    public async Task<int> PurgeFinishedAsync(CancellationToken cancellationToken)
    {
        long cutoff = (_time.GetUtcNow() - Retention).ToUnixTimeMilliseconds();
        int purged = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction => transaction.Execute(
                $"""
                DELETE FROM schedule
                WHERE (state IN ('{ScheduleSql.Fired}', '{ScheduleSql.Missed}') AND fired_at < @cutoff)
                   OR (state = '{ScheduleSql.Cancelled}' AND created_at < @cutoff)
                """,
                ("@cutoff", cutoff)),
            cancellationToken).ConfigureAwait(false);
        if (purged > 0)
        {
            SchedulesPurged(_logger, purged);
        }

        return purged;
    }

    public void Dispose()
    {
        Stop();
        _store.Written -= OnScheduleWritten;
        _stopping.Dispose();
    }

    private void Stop()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _timer.Dispose();
        }

        _stopping.Cancel();
    }

    private void OnScheduleWritten(object? sender, EventArgs e) => Request();

    /// <summary>要求一次評估。只設定旗標並在需要時開始評估的迴圈，不等待；可以在任何執行緒（包括寫入者）上呼叫。</summary>
    private void Request()
    {
        lock (_gate)
        {
            if (!_started || _stopped)
            {
                return;
            }

            _requested = true;
            if (_running)
            {
                return;
            }

            _running = true;
        }

        _ = Task.Run(PumpAsync, CancellationToken.None);
    }

    /// <summary>
    /// 評估的迴圈：一次只有一個在執行。每一輪開始前清除要求的旗標，之後的要求會讓迴圈再跑一輪，
    /// 所以任何寫入或事件之後一定有一輪在它之後讀取資料。
    /// </summary>
    private async Task PumpAsync()
    {
        while (true)
        {
            bool run;
            TaskCompletionSource? idle = null;
            lock (_gate)
            {
                run = _requested && !_stopped;
                if (run)
                {
                    _requested = false;
                }
                else
                {
                    _running = false;
                    idle = _idle;
                    _idle = null;
                }
            }

            if (!run)
            {
                idle?.TrySetResult();
                return;
            }

            await EvaluateAsync().ConfigureAwait(false);
        }
    }

#pragma warning disable CA1031 // 評估的任何失敗都只記錄，稍後再評估；不讓背景的迴圈結束
    /// <summary>處理所有到期的排程（每個一個交易），再為下一個到期或重試的時間設定計時器。</summary>
    private async Task EvaluateAsync()
    {
        DateTimeOffset? wake;
        try
        {
            while (true)
            {
                Step step = await StepAsync().ConfigureAwait(false);
                if (step.Outcome == StepOutcome.Idle)
                {
                    wake = step.Wake;
                    break;
                }
            }
        }
        catch (Exception) when (_stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            EvaluationFailed(_logger, exception);
            wake = _time.GetUtcNow() + RetryDelay;
        }

        Arm(wake);
    }

    /// <summary>處理最早到期的一個排程。處理常式（或同一個交易中的任何工作）失敗時記錄並讓那個排程等待重試，不擲出。</summary>
    private async Task<Step> StepAsync()
    {
        var attempt = new Attempt();
        Step step;
        try
        {
            step = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => Process(transaction, attempt),
                _stoppingToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (attempt.Row is { } row && !_stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset retryAt = _time.GetUtcNow() + RetryDelay;
            lock (_gate)
            {
                _retryAt[row.Id] = retryAt;
            }

            HandlerFailed(_logger, exception, row.Id, row.Kind, row.OwnerId, RetryDelay);
            return new Step(StepOutcome.Failed, null);
        }

        switch (step.Outcome)
        {
            case StepOutcome.Fired:
                ScheduleFired(_logger, step.Row!.Id, step.Row.Kind, step.Row.OwnerId);
                break;
            case StepOutcome.Missed:
                ScheduleMissed(_logger, step.Row!.Id, step.Row.Kind, step.Row.OwnerId);
                break;
            case StepOutcome.Unhandled:
                NoHandler(_logger, step.Row!.Id, step.Row.Kind);
                break;
        }

        return step;
    }
#pragma warning restore CA1031

    /// <summary>在寫入交易中：找出最早到期的排程；到期時以等待中為條件改變狀態並呼叫處理常式。</summary>
    private Step Process(IWriteTransaction transaction, Attempt attempt)
    {
        DateTimeOffset now = _time.GetUtcNow();
        (long[] excluded, DateTimeOffset? retry) = Exclusions(now);
        PendingRow? row = transaction.Query(NextSql, PendingRow.Map, ("@excluded", MailSql.JsonArray(excluded))).FirstOrDefault();
        if (row is null || row.DueAt > now)
        {
            return new Step(StepOutcome.Idle, null, Earliest(row?.DueAt, retry));
        }

        if (!_handlers.TryGetValue(row.Kind, out IScheduleHandler? handler))
        {
            lock (_gate)
            {
                _unhandled.Add(row.Id);
            }

            return new Step(StepOutcome.Unhandled, row);
        }

        bool missed = now > row.DueAt + MissedTolerance;
        attempt.Row = row;
        int changed = transaction.Execute(
            $"UPDATE schedule SET state = @state, fired_at = @now WHERE id = @id AND state = '{ScheduleSql.Pending}'",
            ("@state", missed ? ScheduleSql.Missed : ScheduleSql.Fired),
            ("@now", now.ToUnixTimeMilliseconds()),
            ("@id", row.Id));
        if (changed != 1)
        {
            // 寫入者一次只執行一個交易，同一個交易剛讀到的等待中一定成立
            throw new InvalidOperationException("The schedule changed state within the transaction.");
        }

        if (missed)
        {
            handler.OnMissed(transaction, row.OwnerId);
        }
        else
        {
            handler.OnFired(transaction, row.OwnerId);
        }

        return new Step(missed ? StepOutcome.Missed : StepOutcome.Fired, row);
    }

    /// <summary>這次評估要略過的排程（等待重試中、沒有處理常式），以及最早的重試時間；已到重試時間的不再略過。</summary>
    private (long[] Excluded, DateTimeOffset? Retry) Exclusions(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (long id in _retryAt.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToList())
            {
                _retryAt.Remove(id);
            }

            DateTimeOffset? retry = _retryAt.Count == 0 ? null : _retryAt.Values.Min();
            return ([.. _retryAt.Keys, .. _unhandled], retry);
        }
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? first, DateTimeOffset? second) =>
        (first, second) switch
        {
            (null, _) => second,
            (_, null) => first,
            _ => first < second ? first : second,
        };

    private void Arm(DateTimeOffset? wake)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            TimeSpan delay = Timeout.InfiniteTimeSpan;
            if (wake is { } at)
            {
                delay = at - _time.GetUtcNow();
                delay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay > MaxTimerDelay ? MaxTimerDelay : delay;
            }

            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

#pragma warning disable CA1031 // 背景刪除的任何失敗都只記錄，下一次再試
    private async Task PurgePeriodicallyAsync()
    {
        while (!_stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PurgeFinishedAsync(_stoppingToken).ConfigureAwait(false);
            }
            catch (Exception) when (_stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                PurgeFailed(_logger, exception);
            }

            try
            {
                await Task.Delay(PurgeInterval, _time, _stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Information, Message = "Schedule {Schedule} of kind {Kind} fired for owner {Owner}")]
    private static partial void ScheduleFired(ILogger logger, long schedule, string kind, long owner);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule {Schedule} of kind {Kind} was missed for owner {Owner}; it is handed to the owner and not run automatically")]
    private static partial void ScheduleMissed(ILogger logger, long schedule, string kind, long owner);

    [LoggerMessage(Level = LogLevel.Error, Message = "The handler of schedule {Schedule} of kind {Kind} for owner {Owner} failed; the schedule stays pending and is evaluated again in {Delay}")]
    private static partial void HandlerFailed(ILogger logger, Exception exception, long schedule, string kind, long owner, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Schedule {Schedule} is due but no handler is registered for its kind {Kind}; it stays pending")]
    private static partial void NoHandler(ILogger logger, long schedule, string kind);

    [LoggerMessage(Level = LogLevel.Error, Message = "Evaluating the local schedules failed; they are evaluated again later")]
    private static partial void EvaluationFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} finished schedule(s) past their retention")]
    private static partial void SchedulesPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Deleting finished schedules failed; it is retried at the next run")]
    private static partial void PurgeFailed(ILogger logger, Exception exception);

    private enum StepOutcome
    {
        /// <summary>沒有到期的排程；<see cref="Step.Wake"/> 是下一次要醒來的時間。</summary>
        Idle,
        Fired,
        Missed,
        Unhandled,
        Failed,
    }

    private sealed record Step(StepOutcome Outcome, PendingRow? Row, DateTimeOffset? Wake = null);

    /// <summary>交易中正在處理的排程；交易失敗時據此知道要讓哪一個排程等待重試。</summary>
    private sealed class Attempt
    {
        public PendingRow? Row { get; set; }
    }

    private sealed record PendingRow(long Id, string Kind, long OwnerId, DateTimeOffset DueAt)
    {
        public static PendingRow Map(SqliteDataReader reader) =>
            new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)));
    }
}
