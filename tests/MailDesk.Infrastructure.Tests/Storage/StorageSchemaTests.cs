using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>
/// 移轉指令稿本身的正確性：版本連續、依序套用到空的資料庫不出錯，
/// 而且 schema 的檢查條件確實擋下違反不變條件的資料。
/// </summary>
public sealed class StorageSchemaTests
{
    [Fact]
    public void Migrations_are_numbered_from_one_without_gaps()
    {
        int[] versions = [.. StorageSchema.Migrations.Select(m => m.Version)];

        Assert.NotEmpty(versions);
        Assert.Equal(Enumerable.Range(1, versions.Length), versions);
        Assert.Equal(versions[^1], StorageSchema.LatestVersion);
        Assert.Equal("initial", StorageSchema.Migrations[0].Name);
    }

    [Fact]
    public void Every_migration_applies_to_an_empty_database_in_order()
    {
        using SqliteConnection connection = OpenMigrated();

        string[] tables = [.. Query(connection, "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite%' AND name NOT LIKE 'search_%' ORDER BY name")];

        Assert.Equal(
            ["account", "address_book", "ai_access_audit", "ai_proposal", "ai_proposal_thread", "ai_result", "ai_result_source", "ai_task", "ai_triage", "ai_triage_day", "ai_usage", "archive_upload", "archive_upload_request", "calendar", "calendar_alarm", "calendar_change", "calendar_event", "calendar_invitation", "calendar_resource", "compose_asset", "contact", "contact_change", "contact_group", "contact_group_member", "contact_hidden", "derived_content", "draft", "draft_attachment", "folder", "folder_sync", "identity", "invite_response", "mail_rule", "message", "message_label", "message_part", "oauth_client", "operation", "operation_batch", "operation_target", "placement", "recent_search", "recipient", "reminder", "reminder_request", "restore_hold", "rule_evaluation", "saved_search", "schedule", "signature", "snooze", "submission", "template", "thread", "thread_folder", "thread_reference"],
            tables);
    }

    [Fact]
    public void Search_indexes_are_contentless_and_delete_by_message_id()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO search_unigram (rowid, subject, sender, recipients, body, attachments) VALUES (4194304, '會 議', '', '', '', '')");
        Execute(connection, "INSERT INTO search_trigram (rowid, subject, sender, recipients, body, attachments) VALUES (4194304, 'invoice', '', '', '', '')");

        Assert.Equal("4194304", Query(connection, "SELECT rowid FROM search_unigram WHERE search_unigram MATCH '\"會 議\"'").Single());
        Assert.Equal("4194304", Query(connection, "SELECT rowid FROM search_trigram WHERE search_trigram MATCH '\"voi\"'").Single());

        Execute(connection, "DELETE FROM search_unigram WHERE rowid = 4194304");
        Assert.Empty(Query(connection, "SELECT rowid FROM search_unigram WHERE search_unigram MATCH '\"會\"'"));
    }

    [Theory]
    [InlineData("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'view', 'x', 'inbox')")]
    [InlineData("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'x', 'starred')")]
    [InlineData("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'label', 'x', 'all')")]
    [InlineData("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'Other inbox', 'inbox')")]
    [InlineData("INSERT INTO folder (account_id, kind, path) VALUES (1, 'folder', 'INBOX')")]
    [InlineData("INSERT INTO folder (account_id, kind, path, thread_count, unread_thread_count) VALUES (1, 'folder', 'y', 1, 2)")]
    [InlineData("INSERT INTO folder (account_id, kind, path) VALUES (99, 'folder', 'y')")]
    public void Folder_rows_that_break_an_invariant_are_rejected(string sql)
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");

        Assert.Throws<SqliteException>(() => Execute(connection, sql));
    }

    [Fact]
    public void Download_state_must_agree_with_the_raw_content_reference()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO thread (account_id) VALUES (1)");

        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO message (id, account_id, thread_id, identity_key, received_at, download_state) VALUES (1, 1, 1, 'h:1', 0, 2)"));
        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO message (id, account_id, thread_id, identity_key, received_at, raw_content_hash) VALUES (1, 1, 1, 'h:1', 0, 'abc')"));
    }

    [Fact]
    public void Operation_flags_accept_answered_and_forwarded_after_the_compose_migration()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        Execute(connection, "INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'INBOX', 'inbox')");
        Execute(connection, "INSERT INTO operation_batch (action, thread_count, source, created_at) VALUES ('reply', 1, 'automatic', 0)");

        Execute(connection, "INSERT INTO operation (account_id, batch_id, kind, folder_id, uid_validity, flag, value, created_at) VALUES (1, 1, 'set_flag', 1, 7, 'answered', 1, 0)");
        Execute(connection, "INSERT INTO operation (account_id, batch_id, kind, folder_id, uid_validity, flag, value, created_at) VALUES (1, 1, 'set_flag', 1, 7, 'forwarded', 1, 0)");
        Assert.Throws<SqliteException>(() => Execute(
            connection,
            "INSERT INTO operation (account_id, batch_id, kind, folder_id, uid_validity, flag, value, created_at) VALUES (1, 1, 'set_flag', 1, 7, 'deleted', 1, 0)"));
        Assert.Equal("ok", Query(connection, "PRAGMA integrity_check").Single());
    }

    [Fact]
    public void Accounts_that_exist_before_the_compose_migration_get_their_account_identity()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (connection)
        {
            Execute(connection, "PRAGMA foreign_keys = ON");
            foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version < 5))
            {
                Execute(connection, migration.Sql);
            }

            Execute(connection, "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'Alice', 1, 'imap', 0, 0)");
            foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version >= 5))
            {
                Execute(connection, migration.Sql);
            }

            Assert.Equal("1|a@example.com|Alice|1", Query(connection, "SELECT account_id || '|' || address || '|' || display_name || '|' || is_account FROM identity").Single());
            Assert.Throws<SqliteException>(() => Execute(
                connection,
                "INSERT INTO identity (account_id, address, is_account, sort_order, created_at) VALUES (1, 'b@example.com', 1, 1, 0)"));
            Assert.Throws<SqliteException>(() => Execute(
                connection,
                "INSERT INTO identity (account_id, address, sort_order, created_at) VALUES (1, 'A@EXAMPLE.COM', 1, 0)"));
        }
    }

    private static SqliteConnection OpenMigrated()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            Execute(connection, migration.Sql);
        }

        return connection;
    }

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
