using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 以唯讀連線讀取郵件資料庫。每次讀取在執行緒集區上、一個讀取交易之中執行，看到的是交易中第一個查詢時
/// 已提交的資料；WAL 模式下讀取不會被寫入阻擋，也不會阻擋寫入。
/// </summary>
/// <remarks>
/// 閒置的連線留著給下一次讀取使用，最多保留 <see cref="MaxIdleConnections"/> 條；同時的讀取超過時另開連線，
/// 用完即關閉。閒置的連線沒有進行中的交易，不妨礙寫入者的截斷式檢查點。
/// </remarks>
public sealed class StorageReader(StorageConnectionFactory connections) : IStorageReader, IDisposable
{
    /// <summary>保留的閒置連線數上限。</summary>
    public const int MaxIdleConnections = 4;

    private readonly ConcurrentStack<SqliteConnection> _idle = new();
    private volatile bool _disposed;

    public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (_disposed)
        {
            return Task.FromException<T>(new ObjectDisposedException(nameof(StorageReader)));
        }

        return Task.Run(() => Read(query), cancellationToken);
    }

    /// <summary>關閉閒置的連線；進行中的讀取完成後關閉它們使用的連線，之後的讀取以 <see cref="ObjectDisposedException"/> 失敗。</summary>
    public void Dispose()
    {
        _disposed = true;
        CloseIdle();
    }

    private T Read<T>(Func<SqliteConnection, SqliteTransaction, T> query)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SqliteConnection connection = _idle.TryPop(out SqliteConnection? idle) ? idle : connections.OpenReadConnection();
        bool reusable = false;
        try
        {
            T result;
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
            {
                result = query(connection, transaction);
                transaction.Commit();
            }

            reusable = true;
            return result;
        }
        finally
        {
            // 查詢失敗時連線可能留有未關閉的資料讀取器或其他狀態，不再交給下一次讀取
            Release(connection, reusable);
        }
    }

    private void Release(SqliteConnection connection, bool reusable)
    {
        if (!reusable || _disposed || _idle.Count >= MaxIdleConnections)
        {
            connection.Dispose();
            return;
        }

        _idle.Push(connection);

        // 放回之後才發現已被釋放時，由這裡關閉，否則這條連線會被遺留下來
        if (_disposed)
        {
            CloseIdle();
        }
    }

    private void CloseIdle()
    {
        while (_idle.TryPop(out SqliteConnection? connection))
        {
            connection.Dispose();
        }
    }
}
