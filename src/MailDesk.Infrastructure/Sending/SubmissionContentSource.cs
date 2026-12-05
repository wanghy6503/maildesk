using Dapper;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送的快照：使用者的資料，不可回收。寄送存在時它的快照不被清理；寄送刪除（返回草稿、捨棄、保留期限已過、
/// 帳號被移除）之後不再參照，由內容檔案區的清理回收。
/// </summary>
public sealed class SubmissionContentSource : IContentReferenceSource
{
    public bool IsEvictable => false;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT content_hash FROM submission", transaction: transaction).AsList();
}
