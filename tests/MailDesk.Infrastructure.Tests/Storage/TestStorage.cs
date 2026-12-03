using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>
/// 測試用的儲存：記憶體中的資料庫、已套用所有移轉，寫入在呼叫端的執行緒上立即執行。
/// 它遵守寫入者的契約（交易、依序呼叫交易參與者、失敗時回復、只發布有變更的變更集），
/// 但沒有佇列、優先級與另外的讀取連線，讓儲存之上的元件可以不依賴真正的寫入者測試。
/// </summary>
internal sealed class TestStorage : IStorageWriter, IStorageReader, IChangeSetFeed, IDisposable
{
    private readonly IReadOnlyList<ITransactionParticipant> _participants;
    private readonly List<Action<ChangeSet>> _handlers = [];
    private long _sequence;

    public TestStorage(params ITransactionParticipant[] participants)
    {
        _participants = participants;
        Connection = new SqliteConnection("Data Source=:memory:");
        Connection.Open();
        Run("PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            Run(migration.Sql);
        }
    }

    /// <summary>唯一的連線；測試可以直接以它檢查資料。</summary>
    public SqliteConnection Connection { get; }

    /// <summary>依序發布過的所有變更集。</summary>
    public List<ChangeSet> Published { get; } = [];

    public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        using SqliteTransaction sqliteTransaction = Connection.BeginTransaction();
        var transaction = new WriteTransaction(priority, origin, Connection, sqliteTransaction);
        T result;
        try
        {
            result = work(transaction);
            foreach (ITransactionParticipant participant in _participants)
            {
                participant.BeforeCommit(transaction);
            }

            sqliteTransaction.Commit();
        }
#pragma warning disable CA1031 // 契約要求任何例外都回復交易並交給呼叫端
        catch (Exception exception)
#pragma warning restore CA1031
        {
            sqliteTransaction.Rollback();
            return Task.FromException<T>(exception);
        }

        if (!transaction.Changes.IsEmpty)
        {
            ChangeSet set = transaction.Changes.Build(++_sequence, origin);
            Published.Add(set);
            foreach (Action<ChangeSet> handler in _handlers.ToArray())
            {
                handler(set);
            }
        }

        return Task.FromResult(result);
    }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        using SqliteTransaction transaction = Connection.BeginTransaction(deferred: true);
        return Task.FromResult(query(Connection, transaction));
    }

    public IDisposable Subscribe(Action<ChangeSet> handler)
    {
        _handlers.Add(handler);
        return new Subscription(() => _handlers.Remove(handler));
    }

    public void Dispose() => Connection.Dispose();

    private void Run(string sql)
    {
        using SqliteCommand command = Connection.CreateCommand();
#pragma warning disable CA2100 // 移轉指令稿是組件內嵌的常數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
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

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
