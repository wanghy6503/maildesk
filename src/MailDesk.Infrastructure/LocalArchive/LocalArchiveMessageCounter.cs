using Dapper;
using MailDesk.Infrastructure.Backup;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 本機封存帳號中的郵件數。本機封存的郵件只存在這台電腦、無法從伺服器重新下載，所以備份的清單要列出它，
/// 「目前的設定檔沒有使用者資料」的判斷也要把它算進去。
/// </summary>
public sealed class LocalArchiveMessageCounter : ILocalArchiveMessageCounter
{
    public int Count(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.ExecuteScalar<int>(
            "SELECT count(*) FROM message m JOIN account a ON a.id = m.account_id WHERE a.kind = 'local_archive' AND m.orphaned_at IS NULL",
            transaction: transaction);
}
