using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Data.Sqlite;

namespace MailDesk.SyntheticMail;

/// <summary>
/// 設定檔中資料的指紋：資料庫的 schema 版本、所有物件的定義、每個資料表依所有欄位排序後的每一列，
/// 以及內容檔案區每個檔案的路徑與內容。兩個設定檔的指紋相同，表示資料完全相同。
/// </summary>
/// <remarks>
/// 比較的是邏輯上的內容，不受頁面配置影響：同一台機器上同一組參數產生的資料庫檔案連位元組都相同，
/// 但換了 SQLite 版本或頁面大小時只有邏輯內容會相同。
/// 全文索引的虛擬表本身不讀（不存內容的索引讀不出欄位值），它們的底層資料表照樣比較。
/// </remarks>
public static class ProfileDigest
{
    /// <returns>64 個小寫十六進位字元的 SHA-256。</returns>
    public static string Compute(string profileDirectory)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = layout.DatabaseFile,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            AppendRows(hash, connection, transaction, "PRAGMA user_version");
            AppendRows(hash, connection, transaction, "SELECT type, name, tbl_name, sql FROM sqlite_schema ORDER BY type, name");
            var tables = new List<string>();
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND sql NOT LIKE 'CREATE VIRTUAL TABLE%' ORDER BY name";
                using SqliteDataReader reader = command.ExecuteReader();
                while (reader.Read())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            foreach (string table in tables)
            {
                int columns = ColumnCount(connection, transaction, table);
                string order = string.Join(", ", Enumerable.Range(1, columns).Select(c => c.ToString(CultureInfo.InvariantCulture)));
                Append(hash, "table " + table);
                AppendRows(hash, connection, transaction, $"SELECT * FROM \"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\" ORDER BY {order}");
            }
        }

        if (Directory.Exists(layout.ContentDirectory))
        {
            string temporary = Path.Combine(layout.ContentDirectory, "tmp") + Path.DirectorySeparatorChar;
            IEnumerable<string> files = Directory.EnumerateFiles(layout.ContentDirectory, "*", SearchOption.AllDirectories)
                .Where(f => !f.StartsWith(temporary, StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(layout.ContentDirectory, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
            foreach (string file in files)
            {
                Append(hash, "file " + file);
                hash.AppendData(SHA256.HashData(File.ReadAllBytes(Path.Combine(layout.ContentDirectory, file))));
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static int ColumnCount(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT count(*) FROM pragma_table_info(@table)";
        command.Parameters.AddWithValue("@table", table);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>每個值以型別標記加上內容寫入，空值、整數 1 與文字「1」因此不會混淆。</summary>
    private static void AppendRows(IncrementalHash hash, SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 資料表名稱來自資料庫自己的 schema，並以識別字的方式加上引號
        command.CommandText = sql;
#pragma warning restore CA2100
        using SqliteDataReader reader = command.ExecuteReader();
        Span<byte> number = stackalloc byte[8];
        while (reader.Read())
        {
            hash.AppendData("r"u8);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                object value = reader.GetValue(i);
                switch (value)
                {
                    case DBNull:
                        hash.AppendData("n"u8);
                        break;
                    case long integer:
                        hash.AppendData("i"u8);
                        BinaryPrimitives.WriteInt64LittleEndian(number, integer);
                        hash.AppendData(number);
                        break;
                    case double real:
                        hash.AppendData("f"u8);
                        BinaryPrimitives.WriteDoubleLittleEndian(number, real);
                        hash.AppendData(number);
                        break;
                    case string text:
                        Append(hash, text);
                        break;
                    case byte[] blob:
                        hash.AppendData("b"u8);
                        BinaryPrimitives.WriteInt64LittleEndian(number, blob.Length);
                        hash.AppendData(number);
                        hash.AppendData(blob);
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected value type {value.GetType()}.");
                }
            }
        }
    }

    private static void Append(IncrementalHash hash, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, bytes.Length);
        hash.AppendData("s"u8);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }
}
