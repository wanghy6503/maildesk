using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Backup;

/// <summary>一個資料庫中被參照的內容檔案，依範圍分成兩組。</summary>
/// <param name="User">被任何不可回收的來源參照的雜湊（草稿、待寄、本機封存、簽名與範本的圖片）：兩種範圍都包含。</param>
/// <param name="All">被任何來源參照的雜湊（含 <paramref name="User"/>）：完整快照包含。</param>
/// <param name="Invalid">來源傳回、但不是內容雜湊的值的數量（忽略）。</param>
internal sealed record BackupContentReferences(HashSet<ContentHash> User, HashSet<ContentHash> All, int Invalid);

/// <summary>備份要包含的內容檔案：參照的來源與檔案的大小。</summary>
internal static class BackupContent
{
    /// <summary>
    /// 在一個讀取交易中讀出所有來源參照的雜湊。<paramref name="skipCleared"/> 時略過衍生內容的來源：
    /// 在還沒清空衍生內容的資料庫上估計時，它參照的檔案不會進入備份（同一個檔案也被其他來源參照時仍然計入）。
    /// </summary>
    public static BackupContentReferences ReadReferences(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IEnumerable<IContentReferenceSource> sources,
        bool skipCleared)
    {
        var user = new HashSet<ContentHash>();
        var all = new HashSet<ContentHash>();
        int invalid = 0;
        foreach (IContentReferenceSource source in sources)
        {
            if (skipCleared && source is DerivedContentReferenceSource)
            {
                continue;
            }

            foreach (string value in source.ReadReferencedHashes(connection, transaction))
            {
                if (!ContentHash.TryParse(value, out ContentHash hash))
                {
                    invalid++;
                    continue;
                }

                all.Add(hash);
                if (!source.IsEvictable)
                {
                    user.Add(hash);
                }
            }
        }

        return new BackupContentReferences(user, all, invalid);
    }

    /// <summary>
    /// 內容檔案區中每個內容檔案的大小。只計算放在對應前置資料夾、以內容雜湊命名的檔案，與內容檔案區的清理相同的規則；
    /// 暫存資料夾與其他檔案不計。內容檔案區不存在時是空的。
    /// </summary>
    public static Dictionary<ContentHash, long> Sizes(string contentDirectory, CancellationToken cancellationToken)
    {
        var sizes = new Dictionary<ContentHash, long>();
        var root = new DirectoryInfo(contentDirectory);
        if (!root.Exists)
        {
            return sizes;
        }

        foreach (DirectoryInfo prefix in root.EnumerateDirectories())
        {
            if (prefix.Name.Length != 2 || prefix.Name.AsSpan().ContainsAnyExcept(ContentHash.HexDigits))
            {
                continue;
            }

            try
            {
                foreach (FileInfo file in prefix.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ContentHash.TryParse(file.Name, out ContentHash hash) && file.Name.StartsWith(prefix.Name, StringComparison.Ordinal))
                    {
                        sizes[hash] = file.Length;
                    }
                }
            }
            catch (DirectoryNotFoundException)
            {
                // 內容檔案區的清理剛好移除了空的前置資料夾：裡面沒有檔案
            }
        }

        return sizes;
    }
}
