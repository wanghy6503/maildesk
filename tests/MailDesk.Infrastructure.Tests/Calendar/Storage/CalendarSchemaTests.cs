using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Calendar.Storage;

/// <summary>
/// 行事曆的移轉：既有的帳號得到空的同步設定、同一個帳號的同一個網址只有一個行事曆、資源的版本與等待建立的條件、
/// 刪除帳號時一路串聯刪除，而行事曆或資源消失時意圖保留下來。編輯的移轉之後：既有的意圖原樣保留（識別碼與遞增序號不變，都沒有送出寫入）、
/// 六種編輯的意圖與已分歧的原因、分割與兩個資源的復原的步驟、本機已刪除的資源，以及要寄的邀請（一定要寫明狀態：等待寫入或待寄等）。
/// </summary>
public sealed class CalendarSchemaTests
{
    private const string Account = "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)";

    private const string Calendar = "INSERT INTO calendar (account_id, href, name, is_read_only, ownership, sort_order, created_at) VALUES (1, 'https://dav.example.com/a/work/', 'Work', 0, 'mine', 0, 0)";

    private const string Resource = "INSERT INTO calendar_resource (calendar_id, href, etag, uid, content, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/1.ics', '\"1\"', 'u1', 'x', 'readable', 1, 0)";

    private const string Event = "INSERT INTO calendar_event (resource_id, calendar_id, uid, start_time, end_time, status, transparency, span_start) VALUES (1, 1, 'u1', 'I:2026-12-10T09:00:00.0000000+00:00', 'I:2026-12-10T10:00:00.0000000+00:00', 'confirmed', 'busy', 0)";

    private const string Change = "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, created_at) VALUES (1, 1, 1, 'answer', '{}', 'pending', 0)";

    [Fact]
    public void Existing_accounts_get_an_empty_calendar_section()
    {
        using SqliteConnection connection = Open();
        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version < 24))
        {
            Execute(connection, migration.Sql);
        }

        Execute(connection, Account);
        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version >= 24))
        {
            Execute(connection, migration.Sql);
        }

        Assert.Equal("{}", Scalar(connection, "SELECT calendar_sync FROM account"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
        Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public void An_account_has_one_calendar_per_address_and_a_resource_one_row_per_address()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);

        Assert.Throws<SqliteException>(() => Execute(connection, Calendar));
        Assert.Throws<SqliteException>(() => Execute(connection, Resource));
    }

    [Theory]
    [InlineData("INSERT INTO calendar (account_id, href, name, is_read_only, ownership, sort_order, created_at) VALUES (1, 'https://dav.example.com/b/', 'B', 0, 'shared', 0, 0)")]
    [InlineData("INSERT INTO calendar (account_id, href, name, is_read_only, ownership, server_color, sort_order, created_at) VALUES (1, 'https://dav.example.com/b/', 'B', 0, 'mine', '#ff0000', 0, 0)")]
    [InlineData("INSERT INTO calendar_resource (calendar_id, href, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/2.ics', 'readable', 0, 0)")]
    [InlineData("INSERT INTO calendar_resource (calendar_id, href, etag, content, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/2.ics', '\"2\"', 'x', 'too_large', 2000000, 0)")]
    [InlineData("INSERT INTO calendar_event (resource_id, calendar_id, uid, start_time, end_time, status, transparency, span_start, span_end) VALUES (1, 1, 'u1', 'D:2026-12-10', 'D:2026-12-11', 'confirmed', 'busy', 10, 5)")]
    [InlineData("INSERT INTO calendar_event (resource_id, calendar_id, uid, start_time, end_time, status, transparency, my_address, span_start) VALUES (1, 1, 'u1', 'D:2026-12-10', 'D:2026-12-11', 'confirmed', 'busy', 'a@example.com', 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, created_at) VALUES (1, 'answer', '{}', 'attention', 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, attention_reason, created_at) VALUES (1, 'answer', '{}', 'pending', 'rejected', 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, created_at) VALUES (1, 'move', '{}', 'pending', 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, attention_reason, attention_at, created_at) VALUES (1, 'edit', '{}', 'attention', 'diverged', 0, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, attention_reason, attention_at, diverged_fields, created_at) VALUES (1, 'edit', '{}', 'attention', 'rejected', 0, '[]', 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, step, created_at) VALUES (1, 'edit', '{}', 'pending', 1, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, related_resource_id, created_at) VALUES (1, 'delete', '{}', 'pending', 1, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, step, created_at) VALUES (1, 'split', '{}', 'pending', 2, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, step, created_at) VALUES (1, 'cancel', '{}', 'pending', 1, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, related_resource_id, created_at) VALUES (1, 'cancel', '{}', 'pending', 1, 0)")]
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, written, created_at) VALUES (1, 'edit', '{}', 'pending', 2, 0)")]
    [InlineData("INSERT INTO calendar_resource (calendar_id, href, status, size, local_deleted, updated_at) VALUES (1, 'https://dav.example.com/a/work/2.ics', 'readable', 0, 2, 0)")]
    [InlineData("INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 1, 'reply', '[]', 'x', 's', 't', 'pending', 0)")]
    [InlineData("INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 1, 'request', '{}', 'x', 's', 't', 'pending', 0)")]
    [InlineData("INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 1, 'request', '[]', 'x', 's', 't', 'sent', 0)")]
    [InlineData("INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, created_at) VALUES (1, 1, 'request', '[]', 'x', 's', 't', 0)")]
    [InlineData("INSERT INTO calendar_invitation (account_id, change_id, step, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 1, 2, 'request', '[]', 'x', 's', 't', 'awaiting_write', 0)")]
    public void Rows_that_break_an_invariant_are_rejected(string sql)
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);

        Assert.Throws<SqliteException>(() => Execute(connection, sql));
    }

    [Fact]
    public void A_new_resource_waiting_to_be_created_has_local_content_and_no_version()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);

        Execute(connection, "INSERT INTO calendar_resource (calendar_id, href, local_content, uid, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/new.ics', 'x', 'u', 'readable', 1, 0)");

        Assert.Equal("1", Scalar(connection, "SELECT count(*) FROM calendar_resource WHERE etag IS NULL"));
    }

    [Fact]
    public void A_resource_deleted_here_before_it_was_ever_created_has_neither_a_version_nor_local_content()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);

        Execute(connection, "INSERT INTO calendar_resource (calendar_id, href, status, size, local_deleted, updated_at) VALUES (1, 'https://dav.example.com/a/work/new.ics', 'readable', 0, 1, 0)");

        Assert.Equal("1", Scalar(connection, "SELECT count(*) FROM calendar_resource WHERE etag IS NULL AND local_content IS NULL AND local_deleted = 1"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
    }

    [Fact]
    public void Intents_written_before_the_editing_migration_keep_their_rows_identifiers_and_numbering()
    {
        using SqliteConnection connection = Open();
        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version < 25))
        {
            Execute(connection, migration.Sql);
        }

        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, Event);
        Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, base_etag, state, created_at) VALUES (1, 1, 1, 'answer', '{\"answer\":\"accepted\"}', '\"1\"', 'pending', 5)");
        Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, kind, payload, state, attempts, last_error, attention_reason, attention_at, created_at) VALUES (1, 1, 'add', '{}', 'attention', 3, 'conflict', 'conflicts', 7, 6)");
        Execute(connection, "INSERT INTO calendar_change (account_id, kind, payload, state, created_at) VALUES (1, 'answer', '{}', 'pending', 8)");
        Execute(connection, "DELETE FROM calendar_change WHERE id = 3");

        foreach (Migration migration in StorageSchema.Migrations.Where(m => m.Version >= 25))
        {
            Execute(connection, migration.Sql);
        }

        Assert.Equal(
            "1|1|1|1|answer|{\"answer\":\"accepted\"}|\"1\"|pending|0||||0||5;2|1|1||add|{}||attention|3|conflict|conflicts|7|0||6",
            Scalar(connection, """
                SELECT group_concat(id || '|' || account_id || '|' || ifnull(calendar_id, '') || '|' || ifnull(resource_id, '') || '|' || kind || '|' || payload || '|'
                                    || ifnull(base_etag, '') || '|' || state || '|' || attempts || '|' || ifnull(last_error, '') || '|' || ifnull(attention_reason, '') || '|'
                                    || ifnull(attention_at, '') || '|' || step || '|' || ifnull(related_resource_id, '') || '|' || created_at, ';')
                FROM (SELECT * FROM calendar_change ORDER BY id)
                """));
        Assert.Equal("0", Scalar(connection, "SELECT max(written) FROM calendar_change"));
        Execute(connection, "INSERT INTO calendar_change (account_id, kind, payload, state, created_at) VALUES (1, 'edit', '{}', 'pending', 9)");
        Assert.Equal("4", Scalar(connection, "SELECT max(id) FROM calendar_change"));
        Assert.Equal("0", Scalar(connection, "SELECT local_deleted FROM calendar_resource"));
        Assert.Equal(
            "calendar_change_by_account,calendar_change_by_calendar,calendar_change_by_related,calendar_change_by_resource",
            Scalar(connection, "SELECT group_concat(name, ',') FROM (SELECT name FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'calendar_change' AND name NOT LIKE 'sqlite%' ORDER BY name)"));
        Assert.Equal("ok", Scalar(connection, "PRAGMA integrity_check"));
        Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public void Every_kind_of_editing_intent_and_the_diverged_reason_are_accepted()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, "INSERT INTO calendar_resource (calendar_id, href, local_content, uid, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/rest.ics', 'x', 'u2', 'readable', 1, 0)");

        foreach (string kind in new[] { "create", "edit", "delete", "restore", "cancel" })
        {
            Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, created_at) VALUES (1, 1, 1, '" + kind + "', '{}', 'pending', 0)");
        }

        Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, step, related_resource_id, created_at) VALUES (1, 1, 1, 'split', '{}', 'pending', 1, 2, 0)");
        Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, step, related_resource_id, written, created_at) VALUES (1, 1, 1, 'restore', '{}', 'pending', 1, 2, 1, 0)");
        Execute(connection, "INSERT INTO calendar_change (account_id, kind, payload, state, attention_reason, attention_at, diverged_fields, created_at) VALUES (1, 'edit', '{}', 'attention', 'diverged', 0, '[\"summary\"]', 0)");
        Execute(connection, "INSERT INTO calendar_invitation (account_id, change_id, step, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 7, 1, 'request', '[\"guest@example.org\"]', 'x', 's', 't', 'awaiting_write', 0)");
        Execute(connection, "INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 7, 'cancel', '[\"guest@example.org\"]', 'x', 's', 't', 'pending', 0)");

        Assert.Equal("8", Scalar(connection, "SELECT count(*) FROM calendar_change"));
        Assert.Equal("1:awaiting_write,0:pending", Scalar(connection, "SELECT group_concat(step || ':' || state, ',') FROM (SELECT * FROM calendar_invitation ORDER BY id)"));
    }

    [Fact]
    public void Deleting_the_account_deletes_its_calendars_resources_events_intents_and_invitations()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, Event);
        Execute(connection, Change);
        Execute(connection, "INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (1, 1, 'cancel', '[]', 'x', 's', 't', 'awaiting_write', 0)");

        Execute(connection, "DELETE FROM account WHERE id = 1");

        foreach (string table in new[] { "calendar", "calendar_resource", "calendar_event", "calendar_change", "calendar_invitation" })
        {
            Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM " + table));
        }
    }

    [Fact]
    public void The_remainder_of_a_split_can_disappear_without_losing_the_intent()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, "INSERT INTO calendar_resource (calendar_id, href, local_content, uid, status, size, updated_at) VALUES (1, 'https://dav.example.com/a/work/rest.ics', 'x', 'u2', 'readable', 1, 0)");
        Execute(connection, "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, related_resource_id, created_at) VALUES (1, 1, 1, 'split', '{}', 'pending', 2, 0)");

        Execute(connection, "DELETE FROM calendar_resource WHERE id = 2");

        Assert.Equal("1|", Scalar(connection, "SELECT resource_id || '|' || ifnull(related_resource_id, '') FROM calendar_change"));
    }

    [Fact]
    public void Intents_outlive_the_calendar_and_resource_they_refer_to()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, Event);
        Execute(connection, Change);

        Execute(connection, "DELETE FROM calendar WHERE id = 1");

        Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM calendar_event"));
        Assert.Equal("1|||", Scalar(connection, "SELECT count(*) || '|' || ifnull(calendar_id, '') || '|' || ifnull(resource_id, '') || '|' FROM calendar_change"));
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
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
