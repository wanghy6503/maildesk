using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Snooze;

/// <summary>
/// 稍後處理的服務：使用者的稍後處理、取消與復原，喚回排程的擁有者（種類 <c>snooze</c>），
/// 以及收到別人的新郵件時的提早喚回（主機服務）。只改本機狀態，不送出任何伺服器命令；喚回時的標為未讀經操作日誌。
/// </summary>
/// <remarks>
/// <para>
/// 稍後處理中的討論串恰好有一個等待中的喚回排程：稍後處理（含改時間與復原成稍後處理）在同一個交易中取消舊的排程、建立新的；
/// 取消稍後處理、提早喚回與復原成其他狀態都在同一個交易中取消排程；到期的排程由排程服務改為已觸發或已錯過。
/// </para>
/// <para>
/// 喚回在一個交易中完成：狀態改為已喚回並記下原因與時間、排序時間設為喚回的時刻，並以來源為自動的批次把討論串標為未讀
/// （討論串中最後一封可見的郵件，優先取收件匣中的副本；不進入復原堆疊）。準時到期是 <see cref="SnoozeWakeReason.Due"/>；
/// 排程服務判定錯過（睡眠、關機或程式停住而晚於容許範圍才看到，啟動時與恢復時都會判定）的是 <see cref="SnoozeWakeReason.Late"/>，
/// 一樣立即喚回、不需要使用者確認。提早喚回的記號由 <see cref="SnoozeReplyRecorder"/> 在同步的交易中寫入，
/// 這個服務在那個交易之後（以及啟動時，處理當機前留下的記號）以另一個交易喚回。
/// </para>
/// <para>
/// 稍後處理的狀態改變都發布變更集（討論串與它所屬集合的計數），清單與資料夾窗格因此重新查詢；
/// 使用者的稍後處理、取消與復原的來源是本機操作，清單依本機操作的規則前進到相鄰的項目。
/// </para>
/// </remarks>
public sealed partial class SnoozeService : ISnoozeService, IScheduleHandler, IHostedService, IDisposable
{
    /// <summary>喚回時標為未讀所在的檢視：收件匣，讓策略優先選收件匣中的副本。</summary>
    private static readonly MailboxView InboxView = new(MailboxViewKind.UnifiedInbox);

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly ScheduleStore _schedules;
    private readonly MailOperations _operations;
    private readonly SnoozeReplyRecorder _replies;
    private readonly TimeProvider _time;
    private readonly ILogger<SnoozeService> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationToken _stoppingToken;
    private readonly Lock _gate = new();

    // 以下欄位由 _gate 保護
    private readonly HashSet<ThreadId> _woken = [];
    private bool _started;
    private bool _stopped;
    private bool _requested;
    private bool _running;
    private TaskCompletionSource? _idle;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的讀取。</param>
    /// <param name="schedules">喚回排程的寫入（在稍後處理的交易中建立與取消）。</param>
    /// <param name="operations">喚回時以它在同一個交易中把討論串標為未讀。</param>
    /// <param name="replies">提早喚回的記號與「收到新回覆時提早喚回」的設定。</param>
    /// <param name="timeProvider">現在的時間。</param>
    /// <param name="logger">日誌；只記錄討論串的識別碼、原因與數量。</param>
    public SnoozeService(
        IStorageWriter writer,
        IStorageReader reader,
        ScheduleStore schedules,
        MailOperations operations,
        SnoozeReplyRecorder replies,
        TimeProvider timeProvider,
        ILogger<SnoozeService> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(schedules);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(replies);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _schedules = schedules;
        _operations = operations;
        _replies = replies;
        _time = timeProvider;
        _logger = logger;
        _stoppingToken = _stopping.Token;
        _replies.RepliesRecorded += OnRepliesRecorded;
    }

    /// <inheritdoc />
    public event EventHandler<SnoozeChangedEventArgs>? Changed;

    /// <inheritdoc />
    public bool WakesOnReply => _replies.WakesOnReply;

    string IScheduleHandler.Kind => SnoozeRows.ScheduleKind;

    /// <inheritdoc />
    public void SetWakesOnReply(bool value) => _replies.SetWakesOnReply(value);

    /// <summary>
    /// 開始：在背景處理當機前留下的提早喚回記號（以及開始之前排程服務已經喚回的討論串的通知），不等待它完成。
    /// 開始之前不做背景處理，記號留到開始時處理。
    /// </summary>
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
        return Task.CompletedTask;
    }

    /// <summary>停止：之後不再處理提早喚回；已經在寫入者上執行的交易照常完成。</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 目前沒有進行中或等著進行的背景處理（提早喚回與喚回的通知）時完成；進行中時在之後閒置時完成。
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

    /// <inheritdoc />
    public async Task<SnoozeChange> SnoozeAsync(IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (wakeAt <= _time.GetUtcNow())
        {
            throw new ArgumentOutOfRangeException(nameof(wakeAt), wakeAt, "The wake-up time must be in the future.");
        }

        long wake = wakeAt.ToUnixTimeMilliseconds();
        SnoozeChange change = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                Dictionary<long, long> accounts = Accounts(transaction, threads);
                Dictionary<long, ThreadSnooze> before = SnoozeRows.Read(transaction, accounts.Keys);
                var changed = new List<ThreadId>();
                var restores = new List<SnoozeRestore>();
                foreach (ThreadId thread in threads.Distinct())
                {
                    if (!accounts.TryGetValue(thread.Value, out long account))
                    {
                        continue;
                    }

                    ThreadSnooze? previous = before.GetValueOrDefault(thread.Value);
                    if (previous is { IsSnoozed: true } && previous.WakeAt.ToUnixTimeMilliseconds() == wake)
                    {
                        continue;
                    }

                    WriteSnoozed(transaction, thread.Value, account, wake, now);
                    SnoozeRows.Touch(transaction, thread.Value, account, counts: true);
                    changed.Add(thread);
                    restores.Add(new SnoozeRestore(thread, previous));
                }

                return new SnoozeChange(changed, restores);
            },
            cancellationToken).ConfigureAwait(false);
        if (change.Changed.Count > 0)
        {
            Snoozed(_logger, change.Changed.Count);
            Raise(change.Changed);
        }

        return change;
    }

    /// <inheritdoc />
    public async Task<SnoozeChange> UnsnoozeAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        SnoozeChange change = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                Dictionary<long, ThreadSnooze> before = SnoozeRows.Read(transaction, threads.Select(t => t.Value).Distinct());
                var changed = new List<ThreadId>();
                var restores = new List<SnoozeRestore>();
                foreach (ThreadId thread in threads.Distinct())
                {
                    if (before.GetValueOrDefault(thread.Value) is not { IsSnoozed: true } previous)
                    {
                        continue;
                    }

                    Delete(transaction, thread.Value);
                    SnoozeRows.Touch(transaction, thread.Value, previous.Account.Value, counts: true);
                    changed.Add(thread);
                    restores.Add(new SnoozeRestore(thread, previous));
                }

                return new SnoozeChange(changed, restores);
            },
            cancellationToken).ConfigureAwait(false);
        if (change.Changed.Count > 0)
        {
            Unsnoozed(_logger, change.Changed.Count);
            Raise(change.Changed);
        }

        return change;
    }

    /// <inheritdoc />
    public async Task UndoAsync(SnoozeChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Restores.Count == 0)
        {
            return;
        }

        List<ThreadId> restored = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                Dictionary<long, long> accounts = Accounts(transaction, change.Restores.Select(r => r.Thread).ToList());
                var threads = new List<ThreadId>();
                foreach (SnoozeRestore restore in change.Restores)
                {
                    if (!accounts.TryGetValue(restore.Thread.Value, out long account))
                    {
                        continue;
                    }

                    Delete(transaction, restore.Thread.Value);
                    if (restore.Previous is { } previous)
                    {
                        Restore(transaction, previous, account);
                    }

                    SnoozeRows.Touch(transaction, restore.Thread.Value, account, counts: true);
                    threads.Add(restore.Thread);
                }

                return threads;
            },
            cancellationToken).ConfigureAwait(false);
        if (restored.Count > 0)
        {
            Restored(_logger, restored.Count);
            Raise(restored);
        }
    }

    /// <inheritdoc />
    public Task<ThreadSnooze?> GetAsync(ThreadId thread, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"SELECT {SnoozeRows.Columns} FROM snooze WHERE thread_id = @thread";
                command.Parameters.AddWithValue("@thread", thread.Value);
                using SqliteDataReader reader = command.ExecuteReader();
                return reader.Read() ? SnoozeRows.Map(reader) : null;
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task ClearWakeOrderAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        bool cleared = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long? account = transaction.Int64OrNull(
                    $"UPDATE snooze SET sort_at = NULL WHERE thread_id = @thread AND state = '{SnoozeRows.Woken}' AND sort_at IS NOT NULL RETURNING account_id",
                    ("@thread", thread.Value));
                if (account is not { } value)
                {
                    return false;
                }

                SnoozeRows.Touch(transaction, thread.Value, value, counts: false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (cleared)
        {
            Raise([thread]);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ThreadSnooze>> ListLateWakesAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<ThreadSnooze>>(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"""
                    SELECT {SnoozeRows.Columns} FROM snooze
                    WHERE state = '{SnoozeRows.Woken}' AND woken_reason = @reason AND sort_at IS NOT NULL
                        AND thread_id IN (SELECT id FROM thread WHERE message_count > 0)
                    ORDER BY woken_at DESC, thread_id
                    """;
                command.Parameters.AddWithValue("@reason", SnoozeRows.Name(SnoozeWakeReason.Late));
                using SqliteDataReader reader = command.ExecuteReader();
                var late = new List<ThreadSnooze>();
                while (reader.Read())
                {
                    late.Add(SnoozeRows.Map(reader));
                }

                return late;
            },
            cancellationToken);

    /// <summary>喚回排程準時到期：喚回並標為未讀。</summary>
    void IScheduleHandler.OnFired(IWriteTransaction transaction, long ownerId) => WakeFromSchedule(transaction, ownerId, SnoozeWakeReason.Due);

    /// <summary>喚回排程被錯過（啟動或恢復時才看到）：一樣立即喚回，記為延遲喚回。</summary>
    void IScheduleHandler.OnMissed(IWriteTransaction transaction, long ownerId) => WakeFromSchedule(transaction, ownerId, SnoozeWakeReason.Late);

    public void Dispose()
    {
        Stop();
        _replies.RepliesRecorded -= OnRepliesRecorded;
        _stopping.Dispose();
    }

    /// <summary>以等待中為條件改為稍後處理：取消這個討論串所有等待中的喚回排程，再建立新的一個。</summary>
    private void WriteSnoozed(IWriteTransaction transaction, long thread, long account, long wake, long now)
    {
        transaction.Execute(
            $"""
            INSERT INTO snooze (thread_id, account_id, state, wake_at, snoozed_at) VALUES (@thread, @account, '{SnoozeRows.Snoozed}', @wake, @now)
            ON CONFLICT (thread_id) DO UPDATE SET
                state = '{SnoozeRows.Snoozed}', wake_at = excluded.wake_at, snoozed_at = excluded.snoozed_at,
                woken_reason = NULL, woken_at = NULL, sort_at = NULL, reply_pending = 0
            """,
            ("@thread", thread),
            ("@account", account),
            ("@wake", wake),
            ("@now", now));
        _schedules.Cancel(transaction, SnoozeRows.ScheduleKind, thread);
        _schedules.Create(transaction, SnoozeRows.ScheduleKind, thread, SnoozeRows.Time(wake));
    }

    /// <summary>刪除紀錄並取消等待中的喚回排程。</summary>
    private void Delete(IWriteTransaction transaction, long thread)
    {
        transaction.Execute("DELETE FROM snooze WHERE thread_id = @thread", ("@thread", thread));
        _schedules.Cancel(transaction, SnoozeRows.ScheduleKind, thread);
    }

    /// <summary>還原一筆之前的紀錄；稍後處理中的重新建立喚回排程（喚回時間已過時排程服務立即處理它）。</summary>
    private void Restore(IWriteTransaction transaction, ThreadSnooze previous, long account)
    {
        transaction.Execute(
            """
            INSERT INTO snooze (thread_id, account_id, state, wake_at, snoozed_at, woken_reason, woken_at, sort_at)
            VALUES (@thread, @account, @state, @wake, @snoozed, @reason, @woken, @sort)
            """,
            ("@thread", previous.Thread.Value),
            ("@account", account),
            ("@state", previous.IsSnoozed ? SnoozeRows.Snoozed : SnoozeRows.Woken),
            ("@wake", previous.WakeAt.ToUnixTimeMilliseconds()),
            ("@snoozed", previous.SnoozedAt.ToUnixTimeMilliseconds()),
            ("@reason", previous.WakeReason is { } reason ? SnoozeRows.Name(reason) : null),
            ("@woken", previous.WokenAt?.ToUnixTimeMilliseconds()),
            ("@sort", previous.OrderedAt?.ToUnixTimeMilliseconds()));
        if (previous.IsSnoozed)
        {
            _schedules.Create(transaction, SnoozeRows.ScheduleKind, previous.Thread.Value, previous.WakeAt);
        }
    }

    /// <summary>
    /// 在呼叫端的交易中喚回一個稍後處理中的討論串：改為已喚回、排序時間是現在，並以自動的批次標為未讀。
    /// 討論串不在稍後處理中（已取消、已喚回或已不存在）時不做任何事。
    /// </summary>
    /// <returns>喚回了。</returns>
    private bool Wake(IWriteTransaction transaction, long thread, SnoozeWakeReason reason)
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        long? account = transaction.Int64OrNull(
            $"""
            UPDATE snooze SET state = '{SnoozeRows.Woken}', woken_reason = @reason, woken_at = @now, sort_at = @now, reply_pending = 0
            WHERE thread_id = @thread AND state = '{SnoozeRows.Snoozed}'
            RETURNING account_id
            """,
            ("@reason", SnoozeRows.Name(reason)),
            ("@now", now),
            ("@thread", thread));
        if (account is not { } value)
        {
            return false;
        }

        SnoozeRows.Touch(transaction, thread, value, counts: true);
        _operations.Perform(transaction, new MailAction(MailActionKind.MarkUnread), InboxView, [new ThreadId(thread)], OperationSource.Automatic);
        return true;
    }

    /// <summary>排程服務的交易中：喚回，並在交易結束之後通知（通知要等提交才讀得到新的狀態）。</summary>
    private void WakeFromSchedule(IWriteTransaction transaction, long thread, SnoozeWakeReason reason)
    {
        if (!Wake(transaction, thread, reason))
        {
            return;
        }

        WokenBySchedule(_logger, thread, reason);
        lock (_gate)
        {
            _woken.Add(new ThreadId(thread));
        }

        Request();
    }

    /// <summary>提早喚回所有記為等待提早喚回的討論串；一個交易。</summary>
    private async Task<List<ThreadId>> WakeRepliesAsync(CancellationToken cancellationToken)
    {
        List<ThreadId> woken = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            transaction =>
            {
                List<long> pending = transaction.Query(
                    $"SELECT thread_id FROM snooze WHERE reply_pending = 1 AND state = '{SnoozeRows.Snoozed}' ORDER BY thread_id",
                    r => r.GetInt64(0));
                var threads = new List<ThreadId>();
                foreach (long thread in pending)
                {
                    _schedules.Cancel(transaction, SnoozeRows.ScheduleKind, thread);
                    if (Wake(transaction, thread, SnoozeWakeReason.Reply))
                    {
                        threads.Add(new ThreadId(thread));
                    }
                }

                return threads;
            },
            cancellationToken).ConfigureAwait(false);
        if (woken.Count > 0)
        {
            WokenByReply(_logger, woken.Count);
        }

        return woken;
    }

    private static Dictionary<long, long> Accounts(IWriteTransaction transaction, IReadOnlyList<ThreadId> threads) =>
        transaction.Query(
                "SELECT id, account_id FROM thread WHERE id IN (SELECT value FROM json_each(@ids)) AND message_count > 0",
                r => (Thread: r.GetInt64(0), Account: r.GetInt64(1)),
                ("@ids", MailSql.JsonArray(threads.Select(t => t.Value).Distinct())))
            .ToDictionary(row => row.Thread, row => row.Account);

    private void OnRepliesRecorded(object? sender, EventArgs e) => Request();

    /// <summary>
    /// 要求一次背景處理：提早喚回記號的討論串，然後通知排程喚回的討論串。只設定旗標並在需要時開始迴圈，不等待；
    /// 可以在任何執行緒（包括寫入者的交易中）呼叫。迴圈的寫入一定排在呼叫時正在執行的交易之後，所以通知時已能讀到喚回的結果。
    /// </summary>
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

#pragma warning disable CA1031 // 背景處理的任何失敗都只記錄；下一次要求（新的記號、喚回或重新啟動）再處理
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

            List<ThreadId> changed = [];
            try
            {
                changed.AddRange(await WakeRepliesAsync(_stoppingToken).ConfigureAwait(false));
            }
            catch (Exception) when (_stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ReplyWakeFailed(_logger, exception);
            }

            lock (_gate)
            {
                changed.AddRange(_woken);
                _woken.Clear();
            }

            if (changed.Count > 0)
            {
                Raise([.. changed.Distinct()]);
            }
        }
    }
#pragma warning restore CA1031

    private void Stop()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        _stopping.Cancel();
    }

#pragma warning disable CA1031 // 訂閱者的例外不能讓寫入或背景處理失敗；記錄後忽略
    private void Raise(IReadOnlyList<ThreadId> threads)
    {
        try
        {
            Changed?.Invoke(this, new SnoozeChangedEventArgs(threads));
        }
        catch (Exception exception)
        {
            NotifyFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Information, Message = "Snoozed {Count} conversation(s)")]
    private static partial void Snoozed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unsnoozed {Count} conversation(s)")]
    private static partial void Unsnoozed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored the snooze state of {Count} conversation(s)")]
    private static partial void Restored(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Woke snoozed conversation {Thread} ({Reason})")]
    private static partial void WokenBySchedule(ILogger logger, long thread, SnoozeWakeReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Woke {Count} snoozed conversation(s) early because someone replied")]
    private static partial void WokenByReply(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Waking snoozed conversations that received a reply failed; it is retried at the next reply or start")]
    private static partial void ReplyWakeFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifying a subscriber of a snooze change failed")]
    private static partial void NotifyFailed(ILogger logger, Exception exception);
}
