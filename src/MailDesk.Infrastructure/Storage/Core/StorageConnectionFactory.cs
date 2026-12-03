using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 開啟郵件資料庫的連線，並在每條連線上明確套用相同的設定。內附的 SQLite 建置預設
/// <c>synchronous=FULL</c>、不限制 WAL 檔的大小，所以不能依賴預設值。
/// </summary>
/// <remarks>
/// 連線不使用 Microsoft.Data.Sqlite 的連線池：寫入連線由寫入者獨自持有，讀取連線由讀取端自己集區化，
/// 釋放即真正關閉檔案，設定也只需在開啟時套用一次。
/// </remarks>
public sealed class StorageConnectionFactory
{
    /// <summary>等待其他連線釋放鎖定的上限。</summary>
    public static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 檢查點把 WAL 從頭重用之後，WAL 檔保留的大小上限。持續有讀取時 WAL 會長到數百 MB，
    /// 沒有上限時檢查點之後檔案也不會縮小。
    /// </summary>
    public const long JournalSizeLimit = 64L * 1024 * 1024;

    public StorageConnectionFactory(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
    }

    /// <summary>資料庫檔案的完整路徑；WAL 模式另有同名加上 <c>-wal</c>、<c>-shm</c> 的檔案。</summary>
    public string DatabasePath { get; }

    /// <summary>開啟可寫入的連線；資料庫不存在時建立。只有寫入者與移轉使用。</summary>
    public SqliteConnection OpenWriteConnection()
    {
        SqliteConnection connection = OpenUnconfigured(SqliteOpenMode.ReadWriteCreate);
        try
        {
            Configure(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>開啟唯讀連線。資料庫必須已經由寫入端建立並切換為 WAL。</summary>
    public SqliteConnection OpenReadConnection()
    {
        SqliteConnection connection = OpenUnconfigured(SqliteOpenMode.ReadOnly);
        try
        {
            Configure(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>開啟但尚未套用任何設定的可寫入連線；移轉先以它讀出版本，確定可以處理才套用設定。</summary>
    internal SqliteConnection OpenUnconfigured(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = mode,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>套用連線設定。等待鎖定的時間最先設定，切換日誌模式時才會等待而不是立即失敗。</summary>
    internal static void Configure(SqliteConnection connection)
    {
        SetBusyTimeout(connection, BusyTimeout);

        // 唯讀連線無法切換模式，只會回報目前的模式；資料庫不是 WAL 時讀取會與寫入互相阻擋，不能繼續
        string mode = Convert.ToString(Scalar(connection, "PRAGMA journal_mode = WAL"), CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The mail database could not be switched to WAL mode (journal mode is '{mode}').");
        }

        Execute(connection, "PRAGMA synchronous = NORMAL");
        Execute(connection, "PRAGMA foreign_keys = ON");
        Execute(connection, string.Create(CultureInfo.InvariantCulture, $"PRAGMA journal_size_limit = {JournalSizeLimit}"));
    }

    /// <summary>
    /// 設定等待鎖定的上限。PRAGMA 不接受參數，值是程式中的整數，以不變文化格式化後直接放進敘述。
    /// </summary>
    internal static void SetBusyTimeout(SqliteConnection connection, TimeSpan timeout) =>
        Execute(connection, string.Create(CultureInfo.InvariantCulture, $"PRAGMA busy_timeout = {(long)timeout.TotalMilliseconds}"));

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 敘述只由常數與程式中的整數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 敘述只由常數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }
}
