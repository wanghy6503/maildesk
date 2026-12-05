using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 一個批次在一個帳號中尚未結束或失敗的操作。跨帳號的批次在每個帳號各一個。
/// </summary>
/// <param name="Batch">批次；它的操作只有這個帳號的這些操作。</param>
/// <param name="Account">帳號。</param>
/// <param name="Threads">這些操作的目標郵件所屬的討論串，依識別碼排序、不重複。</param>
public sealed record OpenAccountBatch(LoggedBatch Batch, AccountId Account, IReadOnlyList<ThreadId> Threads);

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

    /// <summary>
    /// 所有帳號中尚未結束或失敗的操作，依帳號、再依批次建立的順序；活動明細與需要處理用它。
    /// 每一列只帶那個帳號的這些操作，跨帳號的批次因此在每個帳號各出現一次。
    /// </summary>
    ValueTask<IReadOnlyList<OpenAccountBatch>> GetOpenBatchesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 有失敗的操作以這個討論串的郵件為目標的批次，在討論串所屬帳號中的那一列，依批次建立的順序；
    /// 閱讀區的行內通知用它。沒有這樣的批次時是空的。
    /// </summary>
    ValueTask<IReadOnlyList<OpenAccountBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>帳號中尚未結束的操作數；狀態列的「N 個變更等待送出」用它。</summary>
    ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken);
}

/// <summary>以郵件資料庫的唯讀連線實作的操作日誌讀取。</summary>
public sealed class StorageOperationReader : IOperationReader
{
    private const string OpenOperationsSql =
        $"SELECT {OperationRows.OperationColumns} FROM operation o"
        + $" WHERE o.account_id = @account AND o.state IN {OperationSql.UnfinishedOrFailed} ORDER BY o.id";

    private const string AllOpenOperationsSql =
        $"SELECT {OperationRows.OperationColumns} FROM operation o"
        + $" WHERE o.state IN {OperationSql.UnfinishedOrFailed} ORDER BY o.account_id, o.id";

    /// <summary>
    /// 討論串所屬帳號中、含有以這個討論串的郵件為目標的失敗操作的批次，連同那些批次在這個帳號中其餘未結束的操作：
    /// 一列的狀態與最後一次的錯誤要看整個批次在這個帳號中的操作，不能只看失敗的那幾個。
    /// </summary>
    private const string ThreadFailedOperationsSql =
        $"""
        SELECT {OperationRows.OperationColumns} FROM operation o
        WHERE o.account_id = (SELECT account_id FROM thread WHERE id = @thread)
          AND o.state IN {OperationSql.UnfinishedOrFailed}
          AND o.batch_id IN (
              SELECT f.batch_id FROM operation f
              JOIN operation_target ft ON ft.operation_id = f.id
              JOIN message m ON m.id = ft.message_id
              WHERE f.state = '{OperationSql.Failed}' AND m.thread_id = @thread)
        ORDER BY o.id
        """;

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

    public async ValueTask<IReadOnlyList<OpenAccountBatch>> GetOpenBatchesAsync(CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            IReadOnlyList<OpenAccountBatch> (connection, transaction) =>
                AccountBatches(connection, transaction, Query(connection, transaction, AllOpenOperationsSql, OperationRows.ReadOperation)),
            cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<OpenAccountBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            IReadOnlyList<OpenAccountBatch> (connection, transaction) => AccountBatches(
                connection,
                transaction,
                Query(connection, transaction, ThreadFailedOperationsSql, OperationRows.ReadOperation, ("@thread", thread.Value))),
            cancellationToken).ConfigureAwait(false);

    public async ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = Command(connection, transaction, UnfinishedCountSql, ("@account", account.Value));
                return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 把操作接上它們的目標、批次與目標郵件所屬的討論串，再依批次與帳號分組；
    /// 結果依帳號、再依批次排序，與分組前的順序無關。
    /// </summary>
    private static List<OpenAccountBatch> AccountBatches(
        SqliteConnection connection,
        SqliteTransaction transaction,
        List<LoggedOperation> operations)
    {
        if (operations.Count == 0)
        {
            return [];
        }

        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(operations.Select(o => o.Id)));
        List<LoggedOperation> complete = OperationRows.Attach(
            operations,
            Query(
                connection,
                transaction,
                $"SELECT {OperationRows.TargetColumns} FROM operation_target t"
                + " WHERE t.operation_id IN (SELECT value FROM json_each(@ids)) ORDER BY t.id",
                OperationRows.ReadTarget,
                ids));
        ILookup<long, ThreadId> threads = Query(
                connection,
                transaction,
                "SELECT DISTINCT t.operation_id, m.thread_id FROM operation_target t JOIN message m ON m.id = t.message_id"
                + " WHERE t.operation_id IN (SELECT value FROM json_each(@ids))",
                r => (Operation: r.GetInt64(0), Thread: new ThreadId(r.GetInt64(1))),
                ids)
            .ToLookup(row => row.Operation, row => row.Thread);
        Dictionary<long, LoggedBatch> batches = Query(
                connection,
                transaction,
                "SELECT " + OperationRows.BatchColumns + " FROM operation_batch b"
                + " WHERE b.id IN (SELECT value FROM json_each(@batches))",
                r => OperationRows.ReadBatch(r, []),
                ("@batches", MailSql.JsonArray(complete.Select(o => o.Batch).Distinct())))
            .ToDictionary(batch => batch.Id);

        return
        [
            .. complete
                .GroupBy(operation => (operation.Batch, operation.Account))
                .Select(group => new OpenAccountBatch(
                    batches[group.Key.Batch] with { Operations = [.. group] },
                    group.Key.Account,
                    [.. group.SelectMany(operation => threads[operation.Id]).Distinct().OrderBy(thread => thread.Value)]))
                .OrderBy(row => row.Account.Value)
                .ThenBy(row => row.Batch.Id),
        ];
    }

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
