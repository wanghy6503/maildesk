using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 本機封存的移轉：帳號的種類與供應者的對應、每個設定檔最多一個本機封存、副本的世代與 UID 一起有或一起沒有、
/// 每封郵件最多一份本機副本，以及移轉前就存在的資料維持有效。
/// </summary>
public sealed class LocalArchiveSchemaTests
{
    [Fact]
    public void Existing_accounts_become_server_accounts_and_keep_their_copies_valid()
    {
        using SqliteConnection connection = Open();
        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version < 21))
        {
            Execute(connection, migration.Sql);
        }

        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");
        Execute(connection, "INSERT INTO thread (account_id) VALUES (1)");
        Execute(connection, "INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1, 1, 1, 'h:1', 0)");
        Execute(connection, "INSERT INTO placement (message_id, folder_id, uid_validity, uid) VALUES (1, 1, 7, 3)");

        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version >= 21))
        {
            Execute(connection, migration.Sql);
        }

        Assert.Equal("server", Scalar(connection, "SELECT kind FROM account"));
        Assert.Equal("7|3", Scalar(connection, "SELECT uid_validity || '|' || uid FROM placement"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
        Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public void A_local_archive_has_no_provider_and_a_server_account_must_have_one()
    {
        using SqliteConnection connection = OpenMigrated();

        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'Archive', 1, NULL, 'local_archive', 0, 0)");

        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, NULL, 1, 0)"));
        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'B', 1, 'imap', 'local_archive', 1, 0)"));
        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'C', 1, NULL, 'elsewhere', 1, 0)"));
    }

    [Fact]
    public void A_profile_has_at_most_one_local_archive()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'Archive', 1, NULL, 'local_archive', 0, 0)");

        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'Second', 2, NULL, 'local_archive', 1, 0)"));
    }

    [Fact]
    public void A_copy_has_both_an_epoch_and_a_uid_or_neither_and_a_message_has_one_local_copy_at_most()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at) VALUES ('', 'Archive', 1, NULL, 'local_archive', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path) VALUES (1, 'folder', 'Imported')");
        Execute(connection, "INSERT INTO folder (account_id, kind, path) VALUES (1, 'folder', 'Other')");
        Execute(connection, "INSERT INTO thread (account_id) VALUES (1)");
        Execute(connection, "INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1, 1, 1, 'a:1', 0)");

        Execute(connection, "INSERT INTO placement (message_id, folder_id, flags) VALUES (1, 1, 1)");

        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO placement (message_id, folder_id) VALUES (1, 2)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO placement (message_id, folder_id, uid_validity) VALUES (1, 2, 5)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO placement (message_id, folder_id, uid) VALUES (1, 2, 5)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO placement (message_id, folder_id, uid_validity, uid) VALUES (1, 2, 0, 5)"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
    }

    [Fact]
    public void Server_copies_keep_their_unique_identity_in_a_folder()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");
        Execute(connection, "INSERT INTO thread (account_id) VALUES (1)");
        Execute(connection, "INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1, 1, 1, 'h:1', 0)");
        Execute(connection, "INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (2, 1, 1, 'h:2', 0)");
        Execute(connection, "INSERT INTO placement (message_id, folder_id, uid_validity, uid) VALUES (1, 1, 7, 3)");

        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO placement (message_id, folder_id, uid_validity, uid) VALUES (2, 1, 7, 3)"));
    }

    [Fact]
    public void An_upload_records_its_content_and_finishes_only_in_a_final_state()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");
        Execute(connection, "INSERT INTO archive_upload_request (account_id, folder_id, created_at) VALUES (1, 1, 0)");
        string hash = new('a', 64);

        Execute(connection, $"INSERT INTO archive_upload (request_id, content_hash, created_at) VALUES (1, '{hash}', 0)");

        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO archive_upload (request_id, content_hash, created_at) VALUES (1, 'ABC', 0)"));
        Assert.Throws<SqliteException>(() => Execute(connection, $"INSERT INTO archive_upload (request_id, content_hash, state, created_at) VALUES (1, '{hash}', 'done', 0)"));
        Assert.Throws<SqliteException>(() => Execute(connection, $"INSERT INTO archive_upload (request_id, content_hash, result_uid_validity, result_uid, created_at) VALUES (1, '{hash}', 1, 2, 0)"));
        Execute(connection, $"INSERT INTO archive_upload (request_id, content_hash, state, result_uid_validity, result_uid, created_at, finished_at) VALUES (1, '{hash}', 'done', 1, 2, 0, 1)");
    }

    private static SqliteConnection Open()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys = ON");
        return connection;
    }

    private static SqliteConnection OpenMigrated()
    {
        SqliteConnection connection = Open();
        foreach (Migration migration in StorageSchema.Migrations)
        {
            Execute(connection, migration.Sql);
        }

        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的常數 SQL
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static string? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的常數 SQL
        command.CommandText = sql;
#pragma warning restore CA2100
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
