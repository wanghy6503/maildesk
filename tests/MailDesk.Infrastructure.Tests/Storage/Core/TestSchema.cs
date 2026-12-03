using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>寫入者與讀取端的測試不依賴郵件的 schema：只用一個資料表記錄寫入的值與順序。</summary>
internal static class TestSchema
{
    public static readonly IReadOnlyList<Migration> Migrations =
    [
        new Migration(1, "items", "CREATE TABLE item (id INTEGER PRIMARY KEY, value TEXT NOT NULL) STRICT;"),
    ];

    public static void Insert(IWriteTransaction transaction, string value)
    {
        using SqliteCommand command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = "INSERT INTO item (value) VALUES ($value)";
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    public static long Count(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT count(*) FROM item";
        return (long)command.ExecuteScalar()!;
    }

    public static List<string> Values(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM item ORDER BY id";
        using SqliteDataReader reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
