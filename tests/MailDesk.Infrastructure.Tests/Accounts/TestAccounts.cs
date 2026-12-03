using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>帳號列的建立屬於帳號的建立流程；這裡的測試只需要一列存在的帳號，直接以 SQL 插入。</summary>
internal static class TestAccounts
{
    /// <summary>插入一列連線設定為預設值（空物件）的帳號。</summary>
    public static void Insert(SqliteConnection connection, long account)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at)
            VALUES ($id, 'user@example.com', 'User', 1, 'imap', $id, 0)
            """;
        command.Parameters.AddWithValue("$id", account);
        command.ExecuteNonQuery();
    }

    public static string ReadSettings(SqliteConnection connection, long account)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT settings FROM account WHERE id = $id";
        command.Parameters.AddWithValue("$id", account);
        return (string)command.ExecuteScalar()!;
    }

    public static void WriteSettings(SqliteConnection connection, long account, string content)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE account SET settings = $settings WHERE id = $id";
        command.Parameters.AddWithValue("$settings", content);
        command.Parameters.AddWithValue("$id", account);
        command.ExecuteNonQuery();
    }
}
