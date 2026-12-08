using Dapper;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 通訊錄資料表的不變條件：「這台電腦」恰好一本而且不能刪除，同步的通訊錄屬於帳號，伺服器識別在帳號或通訊錄中唯一，
/// 群組的成員與群組在同一本通訊錄，待送出變更的狀態與對象一致；帳號被刪除時它的通訊錄、聯絡人、群組與變更一併刪除。
/// </summary>
public sealed class ContactSchemaTests
{
    private const string Account = "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)";

    private const string SyncedBook = "INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (1, 'carddav', 'https://dav.example.com/a/', 'A', 0)";

    [Theory]
    [InlineData("INSERT INTO contact (address_book_id, fields, display_name, emails, created_at, modified_at) VALUES (1, '[]', '', '[]', 0, 0)")]
    [InlineData("INSERT INTO contact (address_book_id, fields, display_name, emails, created_at, modified_at) VALUES (1, '{}', '', '{}', 0, 0)")]
    [InlineData("INSERT INTO contact (address_book_id, fields, display_name, emails, created_at, modified_at) VALUES (1, 'not json', '', '[]', 0, 0)")]
    [InlineData("INSERT INTO contact (address_book_id, fields, display_name, emails, created_at, modified_at) VALUES (99, '{}', '', '[]', 0, 0)")]
    [InlineData("INSERT INTO contact (address_book_id, raw, fields, display_name, emails, created_at, modified_at) VALUES (1, 'BEGIN:VCARD', '{}', '', '[]', 0, 0)")]
    [InlineData("INSERT INTO contact (address_book_id, raw_format, fields, display_name, emails, created_at, modified_at) VALUES (1, 'vcard50', '{}', '', '[]', 0, 0)")]
    [InlineData("INSERT INTO contact_hidden (address, hidden_at) VALUES ('Amy@example.com', 0)")]
    [InlineData("INSERT INTO contact_hidden (address, hidden_at) VALUES ('', 0)")]
    [InlineData("INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (NULL, 'local', NULL, '', 0)")]
    [InlineData("INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (NULL, 'carddav', 'https://dav.example.com/', 'A', 0)")]
    [InlineData("INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (1, 'carddav', NULL, 'A', 0)")]
    [InlineData("INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (1, 'local', NULL, 'A', 0)")]
    [InlineData("INSERT INTO address_book (account_id, source, remote_id, name, created_at) VALUES (1, 'carddav', 'https://dav.example.com/a/', 'Again', 0)")]
    [InlineData("DELETE FROM address_book WHERE id = 1")]
    [InlineData("UPDATE address_book SET source = 'carddav' WHERE id = 1")]
    [InlineData("UPDATE address_book SET account_id = NULL WHERE id = 2")]
    public void Rows_that_break_an_invariant_are_rejected(string sql)
    {
        using var storage = new TestStorage();
        storage.Connection.Execute(Account);
        storage.Connection.Execute(SyncedBook);

        Assert.Throws<SqliteException>(() => storage.Connection.Execute(sql));
    }

    [Theory]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (2, 1, 'group_rename', '{}', 'A', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, group_id, kind, payload, title, created_at) VALUES (2, 1, 'update', '{}', 'A', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, group_id, kind, payload, title, created_at) VALUES (2, 1, 1, 'update', '{}', 'A', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, kind, payload, title, created_at) VALUES (2, 'update', '{}', 'A', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, state, created_at) VALUES (2, 1, 'update', '{}', 'A', 'attention', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, attention_reason, created_at) VALUES (2, 1, 'update', '{}', 'A', 'conflict', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, state, attention_reason, created_at) VALUES (2, 1, 'update', '{}', 'A', 'attention', 'rejected', 0)")]
    [InlineData("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (2, 1, 'update', '[]', 'A', 0)")]
    [InlineData("INSERT INTO contact_group_member (group_id, contact_id) VALUES (1, 2)")]
    public void Changes_and_members_that_break_an_invariant_are_rejected(string sql)
    {
        using var storage = new TestStorage();
        SeedSyncedData(storage.Connection);

        Assert.Throws<SqliteException>(() => storage.Connection.Execute(sql));
    }

    [Fact]
    public void Valid_rows_in_every_table_are_accepted()
    {
        using var storage = new TestStorage();
        SeedSyncedData(storage.Connection);

        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (2, 1, 'update', '{}', 'A', 0)");
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, state, attention_reason, created_at) VALUES (2, 1, 'update', '{}', 'A', 'attention', 'conflict', 0)");
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, kind, payload, title, state, attention_reason, created_at) VALUES (2, 'update', '{}', 'A', 'attention', 'not_found', 0)");
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, group_id, kind, payload, title, created_at) VALUES (2, 1, 'group_members', '{}', 'G', 0)");
        storage.Connection.Execute("INSERT INTO contact_hidden (address, hidden_at) VALUES ('amy@example.com', 0)");

        Assert.Equal(4, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_change"));
        Assert.Equal(1, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_group_member"));
    }

    [Fact]
    public void Deleting_the_account_deletes_its_address_books_contacts_groups_and_changes_in_one_statement()
    {
        using var storage = new TestStorage();
        SeedSyncedData(storage.Connection);
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (2, 1, 'update', '{}', 'A', 0)");
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, kind, payload, title, state, attention_reason, created_at) VALUES (2, 'update', '{}', 'A', 'attention', 'rejected', 0)");

        storage.Connection.Execute("DELETE FROM account WHERE id = 1");

        Assert.Equal(1, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM address_book"));
        Assert.Equal(1, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact"));
        Assert.Equal(0, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_group"));
        Assert.Equal(0, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_group_member"));
        Assert.Equal(0, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_change"));
    }

    [Fact]
    public void Deleting_a_contact_removes_its_live_changes_and_memberships()
    {
        using var storage = new TestStorage();
        SeedSyncedData(storage.Connection);
        storage.Connection.Execute("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (2, 1, 'update', '{}', 'A', 0)");

        storage.Connection.Execute("DELETE FROM contact WHERE id = 1");

        Assert.Equal(0, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_change"));
        Assert.Equal(0, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact_group_member"));
    }

    /// <summary>帳號 1、它的 CardDAV 通訊錄 2（聯絡人 1、群組 1 與成員關係），以及「這台電腦」的聯絡人 2。</summary>
    private static void SeedSyncedData(SqliteConnection connection)
    {
        connection.Execute(Account);
        connection.Execute(SyncedBook);
        connection.Execute("INSERT INTO contact (id, address_book_id, remote_id, fields, display_name, emails, created_at, modified_at) VALUES (1, 2, 'https://dav.example.com/a/1.vcf', '{}', 'A', '[]', 0, 0)");
        connection.Execute("INSERT INTO contact (id, address_book_id, fields, display_name, emails, created_at, modified_at) VALUES (2, 1, '{}', 'B', '[\"b@example.com\"]', 0, 0)");
        connection.Execute("INSERT INTO contact_group (id, address_book_id, name, created_at, modified_at) VALUES (1, 2, 'G', 0, 0)");
        connection.Execute("INSERT INTO contact_group_member (group_id, contact_id) VALUES (1, 1)");
    }
}
