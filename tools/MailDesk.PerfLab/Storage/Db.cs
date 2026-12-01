using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Storage;

/// <summary>開啟連線與執行 SQL 的輔助方法；連線設定與產品預定的設定一致。</summary>
internal static class Db
{
    public const int BusyTimeoutMilliseconds = 5000;

    /// <summary>
    /// 寫入連線：WAL、synchronous=NORMAL、外鍵開啟、busy timeout。
    /// 停用連線池，量測時每條連線的生命週期與快取狀態都由呼叫端明確掌握。
    /// </summary>
    public static SqliteConnection OpenWriter(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        connection.Open();
        Execute(connection, "PRAGMA journal_mode=WAL");
        Execute(connection, "PRAGMA synchronous=NORMAL");
        Execute(connection, "PRAGMA foreign_keys=ON");
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
        return connection;
    }

    /// <summary>唯讀連線：讀取者與寫入者分開，WAL 下讀取不阻擋寫入，也不被寫入阻擋。</summary>
    public static SqliteConnection OpenReader(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
        // 先讀一次 schema，之後量到的第一次查詢才不含解析 schema 的時間
        Execute(connection, "SELECT count(*) FROM sqlite_schema");
        return connection;
    }

    public static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    public static T Scalar<T>(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, sql, parameters);
        return (T)Convert.ChangeType(command.ExecuteScalar()!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static List<object?[]> Rows(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = Command(connection, sql);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            object?[] row = new object?[reader.FieldCount];
            for (int i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    public static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 量測工具的 SQL 全部來自程式內的常數，參數值一律綁定
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    /// <summary>讀出單欄整數結果，例如符合條件的郵件識別碼。</summary>
    public static List<long> Ids(SqliteCommand command)
    {
        var ids = new List<long>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    /// <summary>主資料庫檔案在完整檢查點之後的頁數乘以頁大小，即實際占用的磁碟空間。</summary>
    public static long CheckpointAndMeasure(SqliteConnection connection)
    {
        Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE)");
        return Scalar<long>(connection, "PRAGMA page_count") * Scalar<long>(connection, "PRAGMA page_size");
    }
}
