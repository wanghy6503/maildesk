using System.Globalization;
using Dapper;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>一個帳號的統計：只有識別碼、種類與數量，沒有名稱與位址。</summary>
/// <param name="Account">帳號的識別碼。</param>
/// <param name="Kind">帳號的種類（<c>server</c> 或 <c>local_archive</c>）。</param>
/// <param name="Messages">郵件數（不含已成為孤兒的郵件）。</param>
/// <param name="Folders">資料夾與標籤數（不含本機的檢視集合）。</param>
public sealed record AccountStatistics(long Account, string Kind, int Messages, int Folders);

/// <summary>資料庫的統計：診斷匯出的一部分，只有數量與版本。</summary>
/// <param name="SchemaVersion">移轉版本（schema 版本）。</param>
/// <param name="Accounts">每個帳號，依識別碼。</param>
/// <param name="Operations">操作日誌各狀態的數量（狀態名稱到數量）。</param>
/// <param name="Submissions">待寄各狀態的數量（狀態名稱到數量）。</param>
public sealed record DatabaseStatistics(
    int SchemaVersion,
    IReadOnlyList<AccountStatistics> Accounts,
    IReadOnlyDictionary<string, int> Operations,
    IReadOnlyDictionary<string, int> Submissions)
{
    /// <summary>在一個讀取交易中計算，各數量來自同一份快照。</summary>
    public static Task<DatabaseStatistics> ReadAsync(IStorageReader storage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage.ReadAsync(Read, cancellationToken);
    }

    private static DatabaseStatistics Read(SqliteConnection connection, SqliteTransaction transaction)
    {
        int version = Convert.ToInt32(connection.ExecuteScalar("PRAGMA user_version", transaction: transaction), CultureInfo.InvariantCulture);
        List<AccountStatistics> accounts =
        [
            .. connection.Query<(long Id, string Kind, int Messages, int Folders)>(
                """
                SELECT a.id, a.kind,
                       (SELECT count(*) FROM message m WHERE m.account_id = a.id AND m.orphaned_at IS NULL),
                       (SELECT count(*) FROM folder f WHERE f.account_id = a.id AND f.kind <> 'view')
                FROM account a
                ORDER BY a.id
                """,
                transaction: transaction).Select(row => new AccountStatistics(row.Id, row.Kind, row.Messages, row.Folders)),
        ];

        return new DatabaseStatistics(
            version,
            accounts,
            CountByState(connection, transaction, "SELECT state, count(*) FROM operation GROUP BY state ORDER BY state"),
            CountByState(connection, transaction, "SELECT state, count(*) FROM submission GROUP BY state ORDER BY state"));
    }

    private static Dictionary<string, int> CountByState(SqliteConnection connection, SqliteTransaction transaction, string sql) =>
        connection.Query<(string State, int Count)>(sql, transaction: transaction).ToDictionary(row => row.State, row => row.Count, StringComparer.Ordinal);
}
