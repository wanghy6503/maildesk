using System.Globalization;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 以 SQLite 的線上備份取得郵件資料庫的一致性快照，應用程式在這段期間照常寫入；之後在快照的副本上清空衍生內容、AI 結果快取與帳號同步的通訊錄，
/// 再壓實成備份用的資料庫檔案（回復日誌模式的單一檔案，不需要 WAL）。
/// </summary>
/// <remarks>
/// 線上備份分成多步執行才能回報進度與取消。來源連線在第一步之前就開始一個讀取交易，並維持到最後一步：
/// 線上備份沿用來源連線上已經開始的讀取交易，整個過程看到的都是同一個版本，其他連線在這期間的寫入不會讓備份重新開始，
/// WAL 模式下也不會被這個讀取阻擋。所有檔案都寫在呼叫端提供的暫存資料夾（設定檔目錄之中）。
/// </remarks>
internal static class BackupDatabaseSnapshot
{
    /// <summary>
    /// 衍生內容與 AI 結果快取：都可以重新產生，不放進備份。結果快取的來源列與參照由資料庫的外鍵與觸發程序一併清除。
    /// 同步的行事曆是伺服器的快取，資源與事件元件由外鍵一併清除；待送出的行事曆意圖與要寄的行事曆邀請也不放進備份，
    /// 否則還原的設定檔解除暫停之後會送出原來的設定檔可能已經送過的寫入與邀請。帳號的行事曆同步設定保留，還原之後重新同步。
    /// </summary>
    private static readonly string[] ClearedTables = ["derived_content", "ai_result", "calendar_change", "calendar_invitation", "calendar"];

    /// <summary>
    /// 帳號同步的通訊錄是伺服器的快取，不放進備份（還原並重新登入後重新同步）；它們的聯絡人、群組與待送出的變更由外鍵一併刪除。
    /// 「這台電腦」的聯絡人與群組、隱藏的位址與帳號設定中通訊錄的區段保留。
    /// </summary>
    private const string SyncedAddressBooks = "DELETE FROM address_book WHERE source <> 'local'";

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// 取得快照並壓實為 <paramref name="destination"/>。
    /// </summary>
    /// <param name="live">郵件資料庫的連線工廠；以它開啟一條唯讀連線作為線上備份的來源。</param>
    /// <param name="scratchDirectory">暫存資料夾；未壓實的快照寫在這裡，完成後刪除。</param>
    /// <param name="destination">壓實後的資料庫檔案。</param>
    /// <param name="pagesPerStep">線上備份每一步複製的頁數。</param>
    /// <param name="progress">已複製的位元組數與總位元組數。</param>
    /// <param name="cancellationToken">每一步之間檢查；取消時留下的檔案由呼叫端連同暫存資料夾刪除。</param>
    public static void Create(
        StorageConnectionFactory live,
        string scratchDirectory,
        string destination,
        int pagesPerStep,
        Action<long, long>? progress,
        CancellationToken cancellationToken)
    {
        string copy = Path.Combine(scratchDirectory, "snapshot.db");
        using (SqliteConnection source = live.OpenReadConnection())
        using (SqliteConnection target = OpenScratch(copy))
        {
            using SqliteTransaction read = source.BeginTransaction(deferred: true);

            // 延後的交易在第一次讀取時才真正開始，所以先讀一次，之後的每一步都在這個版本上進行
            Scalar(source, read, "SELECT count(*) FROM sqlite_schema");
            long pageSize = Convert.ToInt64(Scalar(source, read, "PRAGMA page_size"), CultureInfo.InvariantCulture);
            Copy(source, target, pagesPerStep, pageSize, progress, cancellationToken);
            read.Commit();
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (SqliteConnection snapshot = OpenScratch(copy))
        {
            // 線上備份連同標頭一起複製，副本也被標成 WAL；改回回復日誌，壓實的結果才是單一個完整的檔案
            Scalar(snapshot, null, "PRAGMA journal_mode = DELETE");
            Execute(snapshot, null, "PRAGMA foreign_keys = ON");
            using (SqliteTransaction prune = snapshot.BeginTransaction())
            {
                foreach (string table in ClearedTables)
                {
                    Execute(snapshot, prune, "DELETE FROM " + table);
                }

                Execute(snapshot, prune, SyncedAddressBooks);

                prune.Commit();
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 壓實到另一個檔案：原地的 VACUUM 會在系統的暫存資料夾建立整個資料庫的副本，那是設定檔目錄以外的位置
            using SqliteCommand vacuum = snapshot.CreateCommand();
            vacuum.CommandText = "VACUUM INTO $path";
            vacuum.Parameters.AddWithValue("$path", destination);
            vacuum.ExecuteNonQuery();
        }

        try
        {
            File.Delete(copy);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 只是想盡早釋放空間；刪不掉時留給呼叫端連同整個暫存資料夾刪除
        }
    }

    /// <summary>以線上備份逐步複製；來源連線上已經有讀取交易。</summary>
    private static void Copy(SqliteConnection source, SqliteConnection target, int pagesPerStep, long pageSize, Action<long, long>? progress, CancellationToken cancellationToken)
    {
        using sqlite3_backup backup = raw.sqlite3_backup_init(target.Handle, "main", source.Handle, "main");
        if (backup.IsInvalid)
        {
            SqliteException.ThrowExceptionForRC(raw.sqlite3_errcode(target.Handle), target.Handle);
        }

        DateTime busySince = DateTime.MinValue;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int result = raw.sqlite3_backup_step(backup, pagesPerStep);
            long total = raw.sqlite3_backup_pagecount(backup);
            long done = total - raw.sqlite3_backup_remaining(backup);
            progress?.Invoke(done * pageSize, total * pageSize);
            if (result == raw.SQLITE_DONE)
            {
                return;
            }

            if (result == raw.SQLITE_OK)
            {
                busySince = DateTime.MinValue;
                continue;
            }

            // 來源或目標暫時被鎖住（例如 WAL 的復原）：短暫等待後重試，持續超過一般的等待上限才失敗
            if (result is raw.SQLITE_BUSY or raw.SQLITE_LOCKED)
            {
                DateTime now = DateTime.UtcNow;
                busySince = busySince == DateTime.MinValue ? now : busySince;
                if (now - busySince < StorageConnectionFactory.BusyTimeout)
                {
                    Thread.Sleep(BusyRetryDelay);
                    continue;
                }
            }

            SqliteException.ThrowExceptionForRC(result, target.Handle);
        }
    }

    private static SqliteConnection OpenScratch(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            Execute(connection, null, string.Create(CultureInfo.InvariantCulture, $"PRAGMA busy_timeout = {(long)StorageConnectionFactory.BusyTimeout.TotalMilliseconds}"));
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只由程式中的常數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只由程式中的常數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }
}
