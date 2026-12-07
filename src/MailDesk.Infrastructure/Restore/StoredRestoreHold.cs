using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Restore;

/// <summary>
/// 保存在郵件資料庫的還原後的暫停：建立時讀出一次（之後只有這個執行個體的解除會改變它），解除時經寫入者保存解除的時間，
/// 交易提交之後才更新記憶體中的狀態並通知訂閱者。
/// </summary>
/// <remarks>
/// 同時的解除依序執行：第二個看到已經解除，不做任何事。訂閱者的處理常式在解除的那個執行緒上依序呼叫，
/// 它擲出的例外記錄後忽略，不影響其他訂閱者。日誌只記錄還原與解除的時間，不記錄郵件或帳號的任何資料。
/// </remarks>
public sealed partial class StoredRestoreHold : IRestoreHold, IDisposable
{
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly List<Action<RestoreHoldState>> _handlers = [];
    private readonly SemaphoreSlim _releasing = new(1, 1);
    private RestoreHoldState _state;

    private StoredRestoreHold(RestoreHoldState state, IStorageWriter writer, TimeProvider time, ILogger logger)
    {
        _state = state;
        _writer = writer;
        _time = time;
        _logger = logger;
    }

    public RestoreHoldState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool IsHeld => State.IsHeld;

    /// <summary>
    /// 讀出郵件資料庫中的暫停。資料庫必須已經移轉到目前的版本（暫停的資料表由移轉建立），所以要在移轉之後才取用。
    /// </summary>
    /// <param name="connections">郵件資料庫的連線工廠；以一條唯讀連線讀取後立即關閉。</param>
    /// <param name="writer">解除時保存解除時間的寫入者。</param>
    /// <param name="time">解除的時間。</param>
    /// <param name="logger">日誌。</param>
    /// <exception cref="SqliteException">資料庫無法開啟或還沒有移轉。</exception>
    public static StoredRestoreHold Load(StorageConnectionFactory connections, IStorageWriter writer, TimeProvider time, ILogger<StoredRestoreHold> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        RestoreHoldState state;
        using (SqliteConnection connection = connections.OpenReadConnection())
        using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
        {
            state = RestoreHoldSql.Read(connection, transaction);
            transaction.Commit();
        }

        if (state.IsHeld)
        {
            Held(logger, state.RestoredAt);
        }

        return new StoredRestoreHold(state, writer, time, logger);
    }

    public IDisposable Subscribe(Action<RestoreHoldState> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(handler);
            }
        });
    }

    public async Task ReleaseAsync(CancellationToken cancellationToken = default) =>
        await ReleaseAsync(alsoInTransaction: null, cancellationToken).ConfigureAwait(false);

    public void Dispose() => _releasing.Dispose();

    /// <summary>
    /// 解除暫停：在一個寫入交易中先執行 <paramref name="alsoInTransaction"/>（例如捨棄未完成的郵件操作），再保存解除的時間；
    /// 兩者一起提交或一起復原。提交之後才更新狀態並通知訂閱者。
    /// </summary>
    /// <returns>這次解除了暫停時為真；已經解除或不是由還原建立時為假，不寫入任何東西。</returns>
    /// <exception cref="InvalidOperationException">資料庫中沒有暫停的紀錄（不應該發生）；交易已復原。</exception>
    internal async Task<bool> ReleaseAsync(Action<IWriteTransaction>? alsoInTransaction, CancellationToken cancellationToken)
    {
        await _releasing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsHeld)
            {
                return false;
            }

            DateTimeOffset releasedAt = RestoreHoldSql.Time(_time.GetUtcNow().ToUnixTimeMilliseconds());
            DateTimeOffset stored = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction =>
                {
                    alsoInTransaction?.Invoke(transaction);
                    return RestoreHoldSql.Release(transaction, releasedAt)
                        ?? throw new InvalidOperationException("The mail database has no restore hold to release.");
                },
                cancellationToken).ConfigureAwait(false);

            RestoreHoldState released;
            Action<RestoreHoldState>[] handlers;
            lock (_gate)
            {
                _state = released = _state with { IsHeld = false, ReleasedAt = stored };
                handlers = [.. _handlers];
            }

            Released(_logger, stored);
            foreach (Action<RestoreHoldState> handler in handlers)
            {
                try
                {
                    handler(released);
                }
#pragma warning disable CA1031 // 訂閱者的例外記錄後忽略，不影響解除與其他訂閱者
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    HandlerFailed(_logger, exception);
                }
            }

            return true;
        }
        finally
        {
            _releasing.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "This profile was restored from a backup at {RestoredAt} and stays on hold: no sync, rules, remote changes or sending until the user resumes")]
    private static partial void Held(ILogger logger, DateTimeOffset? restoredAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "The restore hold was released at {ReleasedAt}; sync and remote changes start")]
    private static partial void Released(ILogger logger, DateTimeOffset releasedAt);

    [LoggerMessage(Level = LogLevel.Error, Message = "A restore hold subscriber threw; the other subscribers were still notified")]
    private static partial void HandlerFailed(ILogger logger, Exception exception);

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
