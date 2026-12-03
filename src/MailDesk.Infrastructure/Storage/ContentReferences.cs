using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 參照內容檔案的一個來源，例如 MIME 部分的內容、完整原始內容、草稿與待寄的內容。
/// 內容檔案區清理時取所有來源參照的雜湊的聯集，沒有被任何來源參照的檔案才可以刪除。
/// </summary>
public interface IContentReferenceSource
{
    /// <summary>
    /// 這個來源參照的內容屬於可以回收的快取，可以重新下載。
    /// 草稿與待寄的內容是使用者的資料，不可回收，它們參照的檔案永遠不被刪除。
    /// </summary>
    bool IsEvictable { get; }

    /// <summary>在一個讀取交易中列出這個來源目前參照的所有內容雜湊（64 個小寫十六進位字元）。</summary>
    IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction);
}
