using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 計算資料庫中本機封存的郵件數，供備份的清單、估計與「目前的設定檔是否沒有使用者資料」的判斷使用。
/// 本機封存的資料表由本機封存的功能定義，由它登錄這個介面的實作；沒有登錄時數量一律是 0。
/// </summary>
public interface ILocalArchiveMessageCounter
{
    /// <summary>在呼叫端的讀取交易中計算；資料庫已經是這個版本的應用程式的 schema。</summary>
    int Count(SqliteConnection connection, SqliteTransaction transaction);
}

/// <summary>備份的清單、估計與還原的盤點共用的查詢：各類資料的數量、帳號的名稱與位址、待寄依狀態的數量。</summary>
internal static class BackupInventoryQueries
{
    /// <summary>各類資料的數量；本機封存的郵件數由 <paramref name="localArchive"/> 計算（沒有時為 0）。</summary>
    public static BackupCounts Counts(SqliteConnection connection, SqliteTransaction transaction, ILocalArchiveMessageCounter? localArchive) => new(
        Accounts: Count(connection, transaction, "SELECT count(*) FROM account"),
        // 編輯中的草稿在清單中另有一封本機草稿郵件，它與被它取代的伺服器副本都已經計入草稿；孤兒不出現在任何清單與計數中
        Messages: Count(
            connection,
            transaction,
            $"SELECT count(*) FROM message WHERE orphaned_at IS NULL AND is_superseded = 0 AND substr(identity_key, 1, 2) <> '{MailStore.LocalDraftKeyPrefix}'"),
        Drafts: Count(connection, transaction, "SELECT count(*) FROM draft WHERE state = 'editing'"),
        Outbox: Count(connection, transaction, "SELECT count(*) FROM submission"),
        LocalSchedules: Count(connection, transaction, "SELECT count(*) FROM schedule WHERE state IN ('pending', 'missed')"),
        Rules: Count(connection, transaction, "SELECT count(*) FROM mail_rule"),
        Templates: Count(connection, transaction, "SELECT count(*) FROM template"),
        // 只算「這台電腦」的聯絡人：帳號同步的通訊錄不放進備份
        Contacts: Count(connection, transaction, "SELECT count(*) FROM contact WHERE address_book_id = 1"),
        LocalArchiveMessages: localArchive?.Count(connection, transaction) ?? 0);

    /// <summary>帳號的名稱與位址，依帳號的排列順序。</summary>
    public static IReadOnlyList<BackupAccount> Accounts(SqliteConnection connection, SqliteTransaction transaction) =>
    [
        .. connection.Query<(string Name, string Address)>(
            "SELECT display_name, address FROM account ORDER BY sort_order, id",
            transaction: transaction).Select(row => new BackupAccount(row.Name, row.Address)),
    ];

    /// <summary>待寄依提交狀態的數量，依狀態的宣告順序；沒有寄送的狀態不列出。</summary>
    public static IReadOnlyList<BackupOutboxState> Outbox(SqliteConnection connection, SqliteTransaction transaction) =>
    [
        .. connection.Query<(string State, int Count)>("SELECT state, count(*) FROM submission GROUP BY state", transaction: transaction)
            .Select(row => new BackupOutboxState(SubmissionSql.ParseState(row.State), row.Count))
            .OrderBy(row => row.State),
    ];

    private static int Count(SqliteConnection connection, SqliteTransaction transaction, string sql) =>
        connection.ExecuteScalar<int>(sql, transaction: transaction);
}
