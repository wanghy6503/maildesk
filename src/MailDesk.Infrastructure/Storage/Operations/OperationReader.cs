using System.Globalization;
using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>讀取操作日誌：復原、活動明細、需要處理與狀態列都經由它。</summary>
public interface IOperationReader
{
    /// <summary>
    /// 一個批次與它的所有操作（含已經結束的），操作與目標都依識別碼排序。復原由後往前處理它們。
    /// 批次不存在時為 <see langword="null"/>。
    /// </summary>
    ValueTask<LoggedBatch?> GetBatchAsync(long batch, CancellationToken cancellationToken);

    /// <summary>
    /// 帳號中還沒結束或失敗的操作，依批次分組、依建立的順序；活動明細與需要處理用它。
    /// 每個批次只帶這個帳號的這些操作，跨帳號的批次因此在每個帳號各出現一次。
    /// </summary>
    ValueTask<IReadOnlyList<LoggedBatch>> GetOpenBatchesAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>帳號中尚未結束的操作數；狀態列的「N 個變更等待送出」用它。</summary>
    ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken);
}

/// <summary>以郵件資料庫的唯讀連線實作的操作日誌讀取。</summary>
public sealed class StorageOperationReader : IOperationReader
{
    private const string OpenOperationsSql =
        $"SELECT {OperationRows.OperationColumns} FROM operation o"
        + $" WHERE o.account_id = @account AND o.state IN {OperationSql.UnfinishedOrFailed} ORDER BY o.id";

    private const string UnfinishedCountSql =
        $"SELECT count(*) FROM operation WHERE account_id = @account AND state IN {OperationSql.Unfinished}";

    private readonly IStorageReader _reader;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    public StorageOperationReader(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public async ValueTask<LoggedBatch?> GetBatchAsync(long batch, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) =>
            {
                List<LoggedOperation> operations = Query(
                    connection,
                    transaction,
                    $"SELECT {OperationRows.OperationColumns} FROM operation o WHERE o.batch_id = @batch ORDER BY o.id",
                    OperationRows.ReadOperation,
                    ("@batch", batch));
                List<LoggedBatch> batches = Batches(
                    connection,
                    transaction,
                    "SELECT " + OperationRows.BatchColumns + " FROM operation_batch b WHERE b.id = @batch",
                    operations,
                    ("@batch", batch));
                return batches.Count > 0 ? batches[0] : null;
            },
            cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<LoggedBatch>> GetOpenBatchesAsync(AccountId account, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            IReadOnlyList<LoggedBatch> (connection, transaction) =>
            {
                List<LoggedOperation> operations = Query(connection, transaction, OpenOperationsSql, OperationRows.ReadOperation, ("@account", account.Value));
                if (operations.Count == 0)
                {
                    return [];
                }

                string ids = "[" + string.Join(',', operations.Select(o => o.Batch.ToString(CultureInfo.InvariantCulture)).Distinct()) + "]";
                return Batches(
                    connection,
                    transaction,
                    "SELECT " + OperationRows.BatchColumns + " FROM operation_batch b"
                    + " WHERE b.id IN (SELECT value FROM json_each(@ids)) ORDER BY b.id",
                    operations,
                    ("@ids", ids));
            },
            cancellationToken).ConfigureAwait(false);

    public async ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = Command(connection, transaction, UnfinishedCountSql, ("@account", account.Value));
                return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>把操作接上它們的目標與批次。</summary>
    private static List<LoggedBatch> Batches(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        List<LoggedOperation> operations,
        params (string Name, object? Value)[] parameters)
    {
        string ids = "[" + string.Join(',', operations.Select(o => o.Id.ToString(CultureInfo.InvariantCulture))) + "]";
        List<LoggedOperation> complete = OperationRows.Attach(
            operations,
            Query(
                connection,
                transaction,
                $"SELECT {OperationRows.TargetColumns} FROM operation_target t"
                + " WHERE t.operation_id IN (SELECT value FROM json_each(@ids)) ORDER BY t.id",
                OperationRows.ReadTarget,
                ("@ids", ids)));
        ILookup<long, LoggedOperation> byBatch = complete.ToLookup(o => o.Batch);
        return Query(connection, transaction, sql, r => OperationRows.ReadBatch(r, [.. byBatch[r.GetInt64(0)]]), parameters);
    }

    private static List<T> Query<T>(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
