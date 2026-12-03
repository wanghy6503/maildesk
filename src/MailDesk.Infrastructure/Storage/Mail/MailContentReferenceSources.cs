using Dapper;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>MIME 部分的內容：可以回收的快取，被回收後可以重新下載。</summary>
public sealed class MessagePartContentSource : IContentReferenceSource
{
    public bool IsEvictable => true;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT content_hash FROM message_part WHERE content_hash IS NOT NULL", transaction: transaction).AsList();
}

/// <summary>郵件的完整原始內容：可以回收的快取，被回收後可以重新下載。</summary>
public sealed class RawMessageContentSource : IContentReferenceSource
{
    public bool IsEvictable => true;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT raw_content_hash FROM message WHERE raw_content_hash IS NOT NULL", transaction: transaction).AsList();
}
