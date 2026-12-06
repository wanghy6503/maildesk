using Dapper;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>
/// 台灣繁體顯示的移轉：既有的帳號升級後沿用全域（覆寫為空），衍生內容表的檢查條件擋下不合法的鍵，
/// 郵件被清除時它的衍生內容隨之刪除。
/// </summary>
public sealed class DisplayConversionMigrationTests
{
    private const int Version = 11;

    [Fact]
    public void The_migration_is_version_eleven()
    {
        Assert.Contains(StorageSchema.Migrations, m => m.Version == Version && m.Name == "display_conversion");
    }

    [Fact]
    public void Existing_accounts_follow_the_global_mode_after_the_upgrade()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase([.. StorageSchema.Migrations.Where(m => m.Version < Version)]);
        using (SqliteConnection connection = scratch.Connections.OpenWriteConnection())
        {
            connection.Execute("INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        }

        MigrationResult result = scratch.Runner(StorageSchema.Migrations).Migrate();

        Assert.Equal(Version - 1, result.PreviousVersion);
        using SqliteConnection read = scratch.Connections.OpenReadConnection();
        Assert.Null(read.ExecuteScalar<string?>("SELECT display_conversion FROM account"));
        Assert.Equal(0, read.ExecuteScalar<long>("SELECT count(*) FROM derived_content"));
    }

    [Theory]
    [InlineData("UPDATE account SET display_conversion = 'traditional'")]
    [InlineData("UPDATE account SET display_conversion = ''")]
    public void Unknown_account_overrides_are_rejected(string sql)
    {
        using SqliteConnection connection = OpenWithMessage();

        Assert.Throws<SqliteException>(() => connection.Execute(sql));
    }

    [Theory]
    [InlineData("UPDATE account SET display_conversion = 'off'")]
    [InlineData("UPDATE account SET display_conversion = 'taiwanCharacters'")]
    [InlineData("UPDATE account SET display_conversion = 'taiwanPhrases'")]
    [InlineData("UPDATE account SET display_conversion = NULL")]
    public void The_three_modes_and_null_are_accepted_as_account_overrides(string sql)
    {
        using SqliteConnection connection = OpenWithMessage();

        connection.Execute(sql);
    }

    [Theory]
    [InlineData("'off'", "'h'", "1")]
    [InlineData("'taiwanPhrases'", "'short'", "1")]
    [InlineData("'taiwanPhrases'", "'h'", "0")]
    public void Derived_content_rows_with_an_invalid_key_are_rejected(string mode, string bodyHash, string pipeline)
    {
        using SqliteConnection connection = OpenWithMessage();
        string body = bodyHash == "'h'" ? $"'{TestMail.Hash(1)}'" : bodyHash;

        Assert.Throws<SqliteException>(() => connection.Execute(
            $"INSERT INTO derived_content VALUES (1, {body}, {mode}, 'e', 'd', 0, {pipeline}, '{TestMail.Hash(2)}', 10, 0)"));
    }

    [Fact]
    public void Each_key_has_one_row_and_deleting_the_message_deletes_its_derived_content()
    {
        using SqliteConnection connection = OpenWithMessage();
        string insert = $"INSERT INTO derived_content VALUES (1, '{TestMail.Hash(1)}', 'taiwanPhrases', 'e', 'd', 0, 1, '{TestMail.Hash(2)}', 10, 0)";
        connection.Execute(insert);
        connection.Execute($"INSERT INTO derived_content VALUES (1, '{TestMail.Hash(1)}', 'taiwanCharacters', 'e', 'd', 0, 1, '{TestMail.Hash(3)}', 10, 0)");

        Assert.Throws<SqliteException>(() => connection.Execute(insert));
        connection.Execute("DELETE FROM message WHERE id = 1");

        Assert.Equal(0, connection.ExecuteScalar<long>("SELECT count(*) FROM derived_content"));
    }

    private static SqliteConnection OpenWithMessage()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            connection.Execute(migration.Sql);
        }

        connection.Execute("INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        connection.Execute("INSERT INTO thread (account_id) VALUES (1)");
        connection.Execute("INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1, 1, 1, 'h:1', 0)");
        return connection;
    }
}
