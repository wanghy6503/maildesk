using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Sync;

/// <summary>
/// 帳號連線與同步加入的資料表與欄位：檢查條件擋下違反不變條件的資料、串聯刪除，
/// 以及第 1 版的資料庫升級之後保留既有的帳號與郵件。
/// </summary>
public sealed class SyncSchemaTests : IDisposable
{
    private readonly SqliteConnection _connection;

    public SyncSchemaTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        Execute("PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            Execute(migration.Sql);
        }

        Execute("INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void Sync_tables_are_the_second_migration()
    {
        Assert.Equal(2, StorageSchema.Migrations[1].Version);
        Assert.Equal("sync", StorageSchema.Migrations[1].Name);
    }

    [Fact]
    public void Checkpoint_holds_a_valid_synced_range()
    {
        Execute("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid, highest_mod_seq) VALUES (1, 7, 100, 40, 12345)");
        Execute("UPDATE folder_sync SET synced_min_uid = 1, verified_at = 1700000000000 WHERE folder_id = 1");

        Assert.Equal("1", Query("SELECT synced_min_uid FROM folder_sync WHERE folder_id = 1").Single());
    }

    [Theory]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (1, 0, 10, 10)")]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (1, 7, 0, 0)")]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (1, 7, 10, 11)")]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (1, 7, 10, 0)")]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid, highest_mod_seq) VALUES (1, 7, 10, 10, 0)")]
    [InlineData("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (99, 7, 10, 10)")]
    public void Checkpoints_that_break_an_invariant_are_rejected(string sql)
    {
        Assert.Throws<SqliteException>(() => Execute(sql));
    }

    [Fact]
    public void Deleting_a_folder_or_its_account_deletes_the_checkpoint_and_the_recipient_history()
    {
        Execute("INSERT INTO folder (account_id, kind, path) VALUES (1, 'folder', 'Archive')");
        Execute("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (1, 7, 10, 10)");
        Execute("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (2, 9, 5, 1)");
        Execute("INSERT INTO recipient (account_id, address, sent_count, last_seen_at) VALUES (1, 'b@example.com', 1, 0)");

        Execute("DELETE FROM folder WHERE id = 2");
        Assert.Equal(["1"], Query("SELECT folder_id FROM folder_sync"));

        Execute("DELETE FROM account WHERE id = 1");
        Assert.Empty(Query("SELECT folder_id FROM folder_sync"));
        Assert.Empty(Query("SELECT address FROM recipient"));
    }

    [Fact]
    public void Recipient_history_is_per_account_and_keyed_by_the_lower_case_address()
    {
        Execute("INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('c@example.com', 'C', 2, 'imap', 1, 0)");
        Execute("INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at) VALUES (1, 'b@example.com', 'B', 2, 9, 0)");
        Execute("INSERT INTO recipient (account_id, address, received_count, last_seen_at) VALUES (2, 'b@example.com', 1, 0)");

        Assert.Throws<SqliteException>(() => Execute("INSERT INTO recipient (account_id, address, last_seen_at) VALUES (1, 'b@example.com', 0)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO recipient (account_id, address, last_seen_at) VALUES (1, 'B@Example.com', 0)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO recipient (account_id, address, last_seen_at) VALUES (1, '', 0)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO recipient (account_id, address, sent_count, last_seen_at) VALUES (1, 'd@example.com', -1, 0)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO recipient (account_id, address, last_seen_at) VALUES (99, 'd@example.com', 0)"));
        Assert.Equal(["1", "2"], Query("SELECT account_id FROM recipient ORDER BY account_id"));
    }

    [Fact]
    public void Oauth_client_registry_holds_one_client_per_provider()
    {
        Execute("INSERT INTO oauth_client (provider, client_id, client_secret, imported_at) VALUES ('google', 'g', '0123456789abcdef0123456789abcdef', 0)");
        Execute("INSERT INTO oauth_client (provider, client_id, tenant, imported_at) VALUES ('microsoft', 'm', 'common', 0)");

        Assert.Throws<SqliteException>(() => Execute("INSERT INTO oauth_client (provider, client_id, client_secret, imported_at) VALUES ('google', 'g2', 'fedcba9876543210fedcba9876543210', 0)"));
        Assert.Equal(["google", "microsoft"], Query("SELECT provider FROM oauth_client ORDER BY provider"));
    }

    [Theory]
    [InlineData("INSERT INTO oauth_client (provider, client_id, imported_at) VALUES ('google', 'g', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, client_secret, imported_at) VALUES ('microsoft', 'm', '0123456789abcdef0123456789abcdef', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, client_secret, tenant, imported_at) VALUES ('google', 'g', '0123456789abcdef0123456789abcdef', 'common', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, client_secret, imported_at) VALUES ('google', 'g', '0123456789ABCDEF0123456789ABCDEF', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, client_secret, imported_at) VALUES ('google', 'g', '..\\secret', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, imported_at) VALUES ('yahoo', 'y', 0)")]
    [InlineData("INSERT INTO oauth_client (provider, client_id, imported_at) VALUES ('microsoft', '', 0)")]
    public void Oauth_clients_that_break_an_invariant_are_rejected(string sql)
    {
        Assert.Throws<SqliteException>(() => Execute(sql));
    }

    [Fact]
    public void Accounts_are_enabled_unless_disabled_and_the_flag_is_a_boolean()
    {
        Assert.Equal("1", Query("SELECT enabled FROM account WHERE id = 1").Single());

        Execute("UPDATE account SET enabled = 0 WHERE id = 1");
        Assert.Throws<SqliteException>(() => Execute("UPDATE account SET enabled = 2 WHERE id = 1"));
    }

    [Fact]
    public void Upgrading_a_version_1_database_keeps_its_accounts_and_messages()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys = ON");
        Execute(connection, StorageSchema.Migrations[0].Sql);
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO thread (account_id) VALUES (1)");
        Execute(connection, "INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1048576, 1, 1, 'h:1', 1000)");

        Execute(connection, StorageSchema.Migrations[1].Sql);

        Assert.Equal(["1"], Query(connection, "SELECT enabled FROM account"));
        Assert.Equal(["h:1"], Query(connection, "SELECT identity_key FROM message WHERE list_unsubscribe IS NULL AND list_unsubscribe_post IS NULL"));
    }

    private void Execute(string sql) => Execute(_connection, sql);

    private List<string> Query(string sql) => Query(_connection, sql);

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static List<string> Query(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        using SqliteDataReader reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        }

        return values;
    }
}
