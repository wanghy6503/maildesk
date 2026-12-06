using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reminders;

/// <summary>
/// 未回覆提醒的服務：使用者的設定、取消與已看過，期限排程的擁有者（種類 <c>reminder</c>），以及撰寫時設定的提醒的生效（主機服務）。
/// 只改本機狀態，不送出任何伺服器命令。
/// </summary>
/// <remarks>
/// <para>
/// 等待中的提醒恰好有一個等待中的期限排程：建立提醒與建立排程在同一個交易中；取消提醒在同一個交易中取消排程並刪除提醒，
/// 自動取消（<see cref="ReminderMailWatcher"/>）在同步的交易中取消排程；到期的排程由排程服務改為已觸發或已錯過。
/// 提醒被串聯刪除時資料庫的觸發程序刪除它的排程。
/// </para>
/// <para>
/// 期限到了（準時或錯過：睡眠、關機或程式停住而晚於容許範圍才看到，啟動時與恢復時都會判定）時，在排程服務的交易中先檢查
/// 討論串有沒有別人在自己那封郵件之後的郵件：有就改為已回覆，沒有才觸發（記下觸發時間、在收件匣中以觸發時間排序、計入需要處理）。
/// </para>
/// <para>
/// 撰寫時的提醒在凍結時記錄、寄送被接受時生效（資料庫的觸發程序），之後由這個服務以另一個交易建立提醒：寄出的郵件同步下來時
/// 以它的討論串，回覆則可以先用來源郵件的討論串。寄送改變之後、寄件副本寫入之後與啟動時各檢查一次。
/// </para>
/// <para>提醒的改變都發布變更集（討論串與它所屬集合的計數），清單與資料夾窗格因此重新查詢；所有方法都可以從任何執行緒呼叫。</para>
/// </remarks>
public sealed partial class ReminderService : IReminderService, IScheduleHandler, IHostedService, IDisposable
{
    private const string AcceptedRequestsSql =
        "SELECT submission_id, account_id, header_message_id, source_message_id, due_at, accepted_at FROM reminder_request WHERE accepted_at IS NOT NULL ORDER BY submission_id";

    private const string AnyAcceptedRequestSql = "SELECT EXISTS (SELECT 1 FROM reminder_request WHERE accepted_at IS NOT NULL)";

    // 只列出可見的討論串（在帳號的所有郵件檢視集合中），與「提醒」檢視一致
    private const string ActiveSql =
        $"""
        SELECT {ReminderRows.Columns} FROM reminder r
        WHERE {ReminderRows.ActiveSql} AND EXISTS (
            SELECT 1 FROM thread_folder tf JOIN folder f ON f.id = tf.folder_id
            WHERE tf.thread_id = r.thread_id AND f.role = '{MailSql.AllMailViewRole}')
        ORDER BY r.due_at, r.thread_id
        """;

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly ScheduleStore _schedules;
    private readonly ReminderMailWatcher _watcher;
    private readonly SubmissionChangeNotifier? _submissions;
    private readonly TimeProvider _time;
    private readonly ILogger<ReminderService> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationToken _stoppingToken;
    private readonly Lock _gate = new();

    // 以下欄位由 _gate 保護
    private readonly HashSet<ThreadId> _changed = [];
    private bool _started;
    private bool _stopped;
    private bool _requested;
    private bool _running;
    private TaskCompletionSource? _idle;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的讀取。</param>
    /// <param name="schedules">期限排程的寫入（在提醒的交易中建立與取消）。</param>
    /// <param name="watcher">自動取消與寄件副本的記號；它記下之後由這個服務通知與建立提醒。</param>
    /// <param name="submissions">寄送改變的通知（撰寫時的提醒在寄送被接受時生效）；沒有寄送時為 <see langword="null"/>。</param>
    /// <param name="timeProvider">現在的時間。</param>
    /// <param name="logger">日誌；只記錄提醒與討論串的識別碼、結果與數量。</param>
    public ReminderService(
        IStorageWriter writer,
        IStorageReader reader,
        ScheduleStore schedules,
        ReminderMailWatcher watcher,
        SubmissionChangeNotifier? submissions,
        TimeProvider timeProvider,
        ILogger<ReminderService> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(schedules);
        ArgumentNullException.ThrowIfNull(watcher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _schedules = schedules;
        _watcher = watcher;
        _submissions = submissions;
        _time = timeProvider;
        _logger = logger;
        _stoppingToken = _stopping.Token;
        _watcher.Recorded += OnMailRecorded;
        if (_submissions is not null)
        {
            _submissions.Changed += OnSubmissionsChanged;
        }
    }

    /// <inheritdoc />
    public event EventHandler<ReminderChangedEventArgs>? Changed;

    string IScheduleHandler.Kind => ReminderRows.ScheduleKind;

    /// <summary>開始：在背景建立已生效的撰寫時提醒（當機前留下的），不等待它完成。開始之前不做背景處理。</summary>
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

    /// <summary>停止：之後不再做背景處理；已經在寫入者上執行的交易照常完成。</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <summary>目前沒有進行中或等著進行的背景處理時完成；進行中時在之後閒置時完成。</summary>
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
    public async Task<ReminderSetStatus> SetAsync(ThreadId thread, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        if (dueAt <= _time.GetUtcNow())
        {
            throw new ArgumentOutOfRangeException(nameof(dueAt), dueAt, "The reminder must be due in the future.");
        }

        long due = dueAt.ToUnixTimeMilliseconds();
        ReminderSetStatus status = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long? account = transaction.Int64OrNull("SELECT account_id FROM thread WHERE id = @thread AND message_count > 0", ("@thread", thread.Value));
                if (account is not { } owner)
                {
                    return ReminderSetStatus.NotFound;
                }

                if (LastOwnMessageId(transaction, thread.Value, owner) is not { } messageId)
                {
                    return ReminderSetStatus.NotFromMe;
                }

                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                long id = Create(transaction, thread.Value, owner, messageId, due, now);
                Created(_logger, id, thread.Value);
                return ReminderSetStatus.Set;
            },
            cancellationToken).ConfigureAwait(false);
        if (status == ReminderSetStatus.Set)
        {
            Raise([thread]);
        }

        return status;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ThreadId>> CancelAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        List<ThreadId> cancelled = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                var changed = new List<ThreadId>();
                foreach (ThreadId thread in threads.Distinct())
                {
                    if (Active(transaction, thread.Value) is not { } active)
                    {
                        continue;
                    }

                    _schedules.Cancel(transaction, ReminderRows.ScheduleKind, active.Id);
                    transaction.Execute("DELETE FROM reminder WHERE id = @id", ("@id", active.Id));
                    ReminderRows.Touch(transaction, thread.Value, active.Account, counts: true);
                    changed.Add(thread);
                }

                return changed;
            },
            cancellationToken).ConfigureAwait(false);
        if (cancelled.Count > 0)
        {
            Cancelled(_logger, cancelled.Count);
            Raise(cancelled);
        }

        return cancelled;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ThreadId>> MarkSeenAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        List<ThreadId> seen = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                var changed = new List<ThreadId>();
                foreach (ThreadId thread in threads.Distinct())
                {
                    long? account = transaction.Int64OrNull(
                        $"UPDATE reminder SET seen = 1, sort_at = NULL WHERE thread_id = @thread AND state = '{ReminderRows.Fired}' AND seen = 0 RETURNING account_id",
                        ("@thread", thread.Value));
                    if (account is not { } owner)
                    {
                        continue;
                    }

                    ReminderRows.Touch(transaction, thread.Value, owner, counts: true);
                    changed.Add(thread);
                }

                return changed;
            },
            cancellationToken).ConfigureAwait(false);
        if (seen.Count > 0)
        {
            MarkedSeen(_logger, seen.Count);
            Raise(seen);
        }

        return seen;
    }

    /// <inheritdoc />
    public Task<ThreadReminder?> GetAsync(ThreadId thread, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"SELECT {ReminderRows.Columns} FROM reminder r WHERE r.thread_id = @thread AND {ReminderRows.ActiveSql}";
                command.Parameters.AddWithValue("@thread", thread.Value);
                using SqliteDataReader reader = command.ExecuteReader();
                return reader.Read() ? ReminderRows.Map(reader) : null;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ThreadReminder>> ListActiveAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<ThreadReminder>>(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = ActiveSql;
                using SqliteDataReader reader = command.ExecuteReader();
                var reminders = new List<ThreadReminder>();
                while (reader.Read())
                {
                    reminders.Add(ReminderRows.Map(reader));
                }

                return reminders;
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task ClearOrderAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        bool cleared = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long? account = transaction.Int64OrNull(
                    "UPDATE reminder SET sort_at = NULL WHERE thread_id = @thread AND sort_at IS NOT NULL RETURNING account_id",
                    ("@thread", thread.Value));
                if (account is not { } owner)
                {
                    return false;
                }

                ReminderRows.Touch(transaction, thread.Value, owner, counts: false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (cleared)
        {
            Raise([thread]);
        }
    }

    /// <summary>期限排程準時到期：沒有回覆時觸發。</summary>
    void IScheduleHandler.OnFired(IWriteTransaction transaction, long ownerId) => Fire(transaction, ownerId, late: false);

    /// <summary>期限排程被錯過（啟動或恢復時才看到）：一樣立即處理，沒有回覆時觸發。</summary>
    void IScheduleHandler.OnMissed(IWriteTransaction transaction, long ownerId) => Fire(transaction, ownerId, late: true);

    public void Dispose()
    {
        Stop();
        _watcher.Recorded -= OnMailRecorded;
        if (_submissions is not null)
        {
            _submissions.Changed -= OnSubmissionsChanged;
        }

        _stopping.Dispose();
    }

    /// <summary>
    /// 討論串最後一封可見、不是草稿的郵件是自己（帳號或它的任何寄件身分）寄的而且有 Message-ID 時，傳回那個 Message-ID；否則為 <see langword="null"/>。
    /// </summary>
    private static string? LastOwnMessageId(IWriteTransaction transaction, long thread, long account)
    {
        List<(string? MessageId, string Addresses)> last = transaction.Query(
            """
            SELECT header_message_id, addresses FROM message
            WHERE thread_id = @thread AND is_visible = 1 AND is_draft = 0 AND orphaned_at IS NULL
            ORDER BY received_at DESC, id DESC LIMIT 1
            """,
            r => (r.StringOrNull(0), r.GetString(1)),
            ("@thread", thread));
        if (last.Count == 0 || string.IsNullOrEmpty(last[0].MessageId))
        {
            return null;
        }

        HashSet<string> own = ReminderRows.OwnAddresses(transaction, [account]).GetValueOrDefault(account) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<EmailAddress> from = MailJson.All(last[0].Addresses).From;
        return from.Any(sender => own.Contains(sender.Address.Trim())) ? last[0].MessageId : null;
    }

    private static (long Id, long Account)? Active(IWriteTransaction transaction, long thread) =>
        transaction.Query(
                $"SELECT r.id, r.account_id FROM reminder r WHERE r.thread_id = @thread AND {ReminderRows.ActiveSql}",
                r => (r.GetInt64(0), r.GetInt64(1)),
                ("@thread", thread))
            is [var row] ? row : null;

    /// <summary>
    /// 在呼叫端的交易中為討論串建立等待中的提醒與它的期限排程，取代原本的有效提醒（同一個交易中取消它的排程並刪除它），
    /// 並刪除這個討論串已回覆的舊紀錄。期限已過時排程服務在交易結束後立即處理它。
    /// </summary>
    /// <returns>新提醒的識別碼。</returns>
    private long Create(IWriteTransaction transaction, long thread, long account, string messageId, long due, long createdAt)
    {
        if (Active(transaction, thread) is { } previous)
        {
            _schedules.Cancel(transaction, ReminderRows.ScheduleKind, previous.Id);
        }

        transaction.Execute("DELETE FROM reminder WHERE thread_id = @thread", ("@thread", thread));
        long id = transaction.Int64(
            $"""
            INSERT INTO reminder (thread_id, account_id, header_message_id, due_at, state, created_at)
            VALUES (@thread, @account, @mid, @due, '{ReminderRows.Pending}', @created) RETURNING id
            """,
            ("@thread", thread),
            ("@account", account),
            ("@mid", messageId),
            ("@due", due),
            ("@created", createdAt));
        _schedules.Create(transaction, ReminderRows.ScheduleKind, id, ReminderRows.Time(due));
        ReminderRows.Touch(transaction, thread, account, counts: true);
        return id;
    }

    /// <summary>排程服務的交易中：等待中的提醒先檢查回覆，有回覆改為已回覆，沒有就觸發；交易結束之後通知。</summary>
    private void Fire(IWriteTransaction transaction, long reminder, bool late)
    {
        List<(long Thread, long Account, string MessageId, long CreatedAt)> rows = transaction.Query(
            $"SELECT thread_id, account_id, header_message_id, created_at FROM reminder WHERE id = @id AND state = '{ReminderRows.Pending}'",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3)),
            ("@id", reminder));
        if (rows is not [var row])
        {
            return;
        }

        if (ReminderRows.HasReply(transaction, row.Account, row.Thread, row.MessageId, row.CreatedAt))
        {
            transaction.Execute($"UPDATE reminder SET state = '{ReminderRows.Replied}' WHERE id = @id", ("@id", reminder));
            RepliedBeforeDue(_logger, reminder, row.Thread);
        }
        else
        {
            long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            transaction.Execute(
                $"UPDATE reminder SET state = '{ReminderRows.Fired}', fired_at = @now, sort_at = @now, seen = 0 WHERE id = @id",
                ("@now", now),
                ("@id", reminder));
            FiredLog(_logger, reminder, row.Thread, late);
        }

        ReminderRows.Touch(transaction, row.Thread, row.Account, counts: true);
        lock (_gate)
        {
            _changed.Add(new ThreadId(row.Thread));
        }

        Request();
    }

    /// <summary>
    /// 建立已生效、而且找得到討論串的撰寫時提醒（一個交易）：寄出的郵件已同步下來時用它的討論串，否則回覆用來源郵件的討論串；
    /// 都找不到的留到寄件副本同步下來。已經有別人的回覆時不建立。起點（建立的時間）是寄送被接受的時間。
    /// </summary>
    private async Task<List<ThreadId>> ActivateAsync(CancellationToken cancellationToken)
    {
        bool any = await _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = AnyAcceptedRequestSql;
                return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
            },
            cancellationToken).ConfigureAwait(false);
        if (!any)
        {
            return [];
        }

        return await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                var threads = new List<ThreadId>();
                foreach ((long submission, long account, string messageId, long? source, long due, long acceptedAt) in transaction.Query(
                    AcceptedRequestsSql,
                    r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.Int64OrNull(3), r.GetInt64(4), r.GetInt64(5))))
                {
                    long? thread = transaction.Int64OrNull(
                            "SELECT thread_id FROM message WHERE account_id = @account AND header_message_id = @mid AND is_draft = 0 AND orphaned_at IS NULL ORDER BY id LIMIT 1",
                            ("@account", account),
                            ("@mid", messageId))
                        ?? (source is { } message
                            ? transaction.Int64OrNull("SELECT thread_id FROM message WHERE id = @id AND orphaned_at IS NULL", ("@id", message))
                            : null);
                    if (thread is not { } target)
                    {
                        continue;
                    }

                    transaction.Execute("DELETE FROM reminder_request WHERE submission_id = @id", ("@id", submission));
                    if (ReminderRows.HasReply(transaction, account, target, messageId, acceptedAt))
                    {
                        RequestAlreadyReplied(_logger, submission, target);
                        continue;
                    }

                    long id = Create(transaction, target, account, messageId, due, acceptedAt);
                    Activated(_logger, submission, id, target);
                    threads.Add(new ThreadId(target));
                }

                return threads;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private void OnMailRecorded(object? sender, ReminderMailEventArgs e)
    {
        lock (_gate)
        {
            foreach (long thread in e.Replied)
            {
                _changed.Add(new ThreadId(thread));
            }
        }

        if (e.Replied.Count > 0)
        {
            AutoCancelled(_logger, e.Replied.Count);
        }

        Request();
    }

    private void OnSubmissionsChanged(object? sender, EventArgs e) => Request();

    /// <summary>
    /// 要求一次背景處理：建立已生效的撰寫時提醒，然後通知改變了的討論串。只設定旗標並在需要時開始迴圈，不等待；
    /// 可以在任何執行緒（包括寫入者的交易中）呼叫。迴圈的寫入一定排在呼叫時正在執行的交易之後，所以通知時已能讀到結果。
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

#pragma warning disable CA1031 // 背景處理的任何失敗都只記錄；下一次要求（寄送改變、新郵件或重新啟動）再處理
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
                // 排在觸發這次要求的交易之後：自動取消與觸發的結果在通知之前已經提交
                await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, static _ => { }, _stoppingToken).ConfigureAwait(false);
                changed.AddRange(await ActivateAsync(_stoppingToken).ConfigureAwait(false));
            }
            catch (Exception) when (_stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ActivationFailed(_logger, exception);
            }

            lock (_gate)
            {
                changed.AddRange(_changed);
                _changed.Clear();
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
            Changed?.Invoke(this, new ReminderChangedEventArgs(threads));
        }
        catch (Exception exception)
        {
            NotifyFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Information, Message = "Created reminder {Reminder} for conversation {Thread}")]
    private static partial void Created(ILogger logger, long reminder, long thread);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled the reminders of {Count} conversation(s)")]
    private static partial void Cancelled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Marked the fired reminders of {Count} conversation(s) as seen")]
    private static partial void MarkedSeen(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminder {Reminder} of conversation {Thread} fired (late: {Late})")]
    private static partial void FiredLog(ILogger logger, long reminder, long thread, bool late);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminder {Reminder} of conversation {Thread} was due but someone had already replied")]
    private static partial void RepliedBeforeDue(ILogger logger, long reminder, long thread);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cancelled {Count} reminder(s) because someone replied")]
    private static partial void AutoCancelled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The reminder requested when sending submission {Submission} became reminder {Reminder} of conversation {Thread}")]
    private static partial void Activated(ILogger logger, long submission, long reminder, long thread);

    [LoggerMessage(Level = LogLevel.Information, Message = "The reminder requested when sending submission {Submission} was dropped: conversation {Thread} already has a reply")]
    private static partial void RequestAlreadyReplied(ILogger logger, long submission, long thread);

    [LoggerMessage(Level = LogLevel.Error, Message = "Creating the reminders requested when sending failed; it is retried at the next change or start")]
    private static partial void ActivationFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifying a subscriber of a reminder change failed")]
    private static partial void NotifyFailed(ILogger logger, Exception exception);
}
