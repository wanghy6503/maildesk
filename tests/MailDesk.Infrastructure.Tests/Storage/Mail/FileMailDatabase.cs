using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 暫存目錄中的檔案資料庫，連線設定與產品的寫入連線相同（WAL、synchronous=NORMAL、外鍵）。
/// 只有交易與交易參與者，沒有佇列與變更集的發布；釋放時刪除整個目錄。
/// </summary>
internal sealed class FileMailDatabase : IDisposable
{
    private readonly string _directory;
    private readonly ITransactionParticipant _participant;

    public FileMailDatabase(ITransactionParticipant participant)
    {
        _participant = participant;
        _directory = Path.Combine(Path.GetTempPath(), "maildesk-mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Connection = new SqliteConnection($"Data Source={Path.Combine(_directory, "mail.db")};Pooling=False");
        Open();
        foreach (Migration migration in StorageSchema.Migrations)
        {
            Run(migration.Sql);
        }
    }

    public SqliteConnection Connection { get; }

    public T Execute<T>(Func<IWriteTransaction, T> work)
    {
        using SqliteTransaction transaction = Connection.BeginTransaction();
        var write = new FileTransaction(Connection, transaction);
        T result = work(write);
        _participant.BeforeCommit(write);
        transaction.Commit();
        return result;
    }

    public void Execute(Action<IWriteTransaction> work) => Execute(t =>
    {
        work(t);
        return true;
    });

    /// <summary>關閉後重新開啟同一個連線物件，模擬寫入者在回復失敗後重新開啟連線。</summary>
    public void Reopen()
    {
        Connection.Close();
        Open();
    }

    public void Dispose()
    {
        Connection.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private void Open()
    {
        Connection.Open();
        Run("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON; PRAGMA journal_size_limit = 67108864");
    }

    private void Run(string sql)
    {
        using SqliteCommand command = Connection.CreateCommand();
#pragma warning disable CA2100 // 固定的連線設定與組件內嵌的移轉指令稿
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private sealed class FileTransaction(SqliteConnection connection, SqliteTransaction transaction) : IWriteTransaction
    {
        private readonly Dictionary<Type, object> _state = [];

        public WritePriority Priority => WritePriority.Sync;

        public ChangeOrigin Origin => ChangeOrigin.Sync;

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
}
