using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Calendar.Storage;

/// <summary>
/// 行事曆的移轉：既有的帳號得到空的同步設定、同一個帳號的同一個網址只有一個行事曆、資源的版本與等待建立的條件、
/// 刪除帳號時一路串聯刪除，而行事曆或資源消失時意圖保留下來。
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
    [InlineData("INSERT INTO calendar_change (account_id, kind, payload, state, created_at) VALUES (1, 'delete', '{}', 'pending', 0)")]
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
    public void Deleting_the_account_deletes_its_calendars_resources_events_and_intents()
    {
        using SqliteConnection connection = OpenMigrated();
        Execute(connection, Account);
        Execute(connection, Calendar);
        Execute(connection, Resource);
        Execute(connection, Event);
        Execute(connection, Change);

        Execute(connection, "DELETE FROM account WHERE id = 1");

        foreach (string table in new[] { "calendar", "calendar_resource", "calendar_event", "calendar_change" })
        {
            Assert.Equal("0", Scalar(connection, "SELECT count(*) FROM " + table));
        }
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
