using Dapper;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>
/// 草稿附件與內嵌圖片的內容：使用者的資料，不可回收。草稿存在時它的附件的內容檔案永遠不被清理；
/// 草稿刪除或寄出之後不再參照，由內容檔案區的清理回收。
/// </summary>
public sealed class DraftAttachmentContentSource : IContentReferenceSource
{
    public bool IsEvictable => false;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT content_hash FROM draft_attachment WHERE content_hash IS NOT NULL", transaction: transaction).AsList();
}
