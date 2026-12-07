using Dapper;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 本機封存的內容：郵件的完整原始內容與由它解出的 MIME 部分，以及還沒結束的上傳要送出的原始內容。
/// 這些是使用者的資料，沒有伺服器可以重新下載，所以不可回收：快取的清除永遠不刪除它們參照的檔案，
/// 備份的「無法重新下載的資料」包含它們。
/// </summary>
/// <remarks>
/// 同一個雜湊也可能被可回收的來源參照（例如完整原始內容的來源列出所有郵件的原始內容）；
/// 檔案只要被任何一個來源參照就不刪除，所以重複列出不影響清理。
/// </remarks>
public sealed class LocalArchiveContentSource : IContentReferenceSource
{
    private const string Sql =
        """
        SELECT m.raw_content_hash FROM message m JOIN account a ON a.id = m.account_id
        WHERE a.kind = 'local_archive' AND m.raw_content_hash IS NOT NULL
        UNION
        SELECT p.content_hash FROM message_part p JOIN message m ON m.id = p.message_id JOIN account a ON a.id = m.account_id
        WHERE a.kind = 'local_archive' AND p.content_hash IS NOT NULL
        UNION
        SELECT content_hash FROM archive_upload WHERE state NOT IN ('done', 'cancelled')
        """;

    public bool IsEvictable => false;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>(Sql, transaction: transaction).AsList();
}
