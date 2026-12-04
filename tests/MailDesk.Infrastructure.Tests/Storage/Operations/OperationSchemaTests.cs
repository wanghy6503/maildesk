using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 操作日誌的資料表：檢查條件擋下與種類、狀態不符的操作，送出中的搬移一定有核對資料，
/// 刪除帳號串聯刪除它的操作，而未結束的操作不會因為集合被刪除而失去資料夾。
/// </summary>
public sealed class OperationSchemaTests : IDisposable
{
    private const string Columns = "account_id, batch_id, kind, state, folder_id, uid_validity, flag, value, label_id, destination_id, through_uid, depends_on, destination_uid_next, progress, created_at, finished_at";

    private readonly SqliteConnection _connection;

    public OperationSchemaTests()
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
        Execute("INSERT INTO folder (account_id, kind, path, role) VALUES (1, 'folder', 'Archive', 'archive')");
        Execute("INSERT INTO folder (account_id, kind, path) VALUES (1, 'folder', 'Projects')");
        Execute("INSERT INTO thread (account_id) VALUES (1)");
        Execute("INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES (1048576, 1, 1, 'h:1', 1000)");
        Execute("INSERT INTO operation_batch (action, thread_count, source, created_at) VALUES ('archive', 1, 'user', 0)");
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void Operations_are_the_fourth_migration()
    {
        Assert.Equal(4, StorageSchema.Migrations[3].Version);
        Assert.Equal("operations", StorageSchema.Migrations[3].Name);
    }

    [Theory]
    [InlineData("1, 1, 'set_flag', 'pending', 1, 7, 'seen', 1, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_label', 'pending', 1, 7, NULL, 0, 3, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'sending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, 40, 'copied', 0, NULL")]
    [InlineData("1, 1, 'expunge', 'sending', 1, 7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'empty_folder', 'pending', 1, 7, NULL, NULL, NULL, NULL, 39, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'done', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, 5")]
    public void Operations_that_match_their_kind_and_state_are_accepted(string values)
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES ({values})");
    }

    [Theory]
    [InlineData("1, 1, 'toggle', 'pending', 1, 7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'running', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_flag', 'pending', 1, 7, NULL, 1, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_flag', 'pending', 1, 7, 'deleted', 1, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_flag', 'pending', 1, 7, 'seen', NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_label', 'pending', 1, 7, NULL, 1, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, 7, NULL, 1, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'expunge', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'empty_folder', 'pending', 1, 7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'expunge', 'pending', 1, 7, NULL, NULL, NULL, NULL, 39, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'set_flag', 'pending', 1, 7, 'seen', 1, NULL, NULL, NULL, NULL, 40, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'sending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', NULL, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, NULL, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, 0, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'done', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, 5")]
    [InlineData("2, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    [InlineData("1, 9, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL")]
    public void Operations_that_break_an_invariant_are_rejected(string values)
    {
        Assert.Throws<SqliteException>(() => Execute($"INSERT INTO operation ({Columns}) VALUES ({values})"));
    }

    [Fact]
    public void An_operation_on_pending_copies_has_no_epoch_until_its_move_is_bound()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'awaiting_destination', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, 40, NULL, 0, NULL)");
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'set_flag', 'pending', 2, NULL, 'seen', 1, NULL, NULL, NULL, 1, NULL, NULL, 0, NULL)");
        Execute("INSERT INTO operation_target (operation_id, message_id, previous) VALUES (2, 1048576, 0)");

        Execute("UPDATE operation SET uid_validity = 9 WHERE id = 2");
        Execute("UPDATE operation_target SET uid = 12 WHERE operation_id = 2");

        Assert.Equal(["12"], Query("SELECT uid FROM operation_target WHERE operation_id = 2"));
    }

    [Fact]
    public void Targets_name_a_copy_once_and_record_previous_values_and_bound_copies()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL)");
        Execute("INSERT INTO operation_target (operation_id, message_id, uid, previous_labels) VALUES (1, 1048576, 5, '[3]')");
        Execute("INSERT INTO operation_target (operation_id, message_id, uid) VALUES (1, 1048576, 6)");

        Assert.Throws<SqliteException>(() => Execute("INSERT INTO operation_target (operation_id, message_id, uid) VALUES (1, 1048576, 5)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO operation_target (operation_id, message_id, uid) VALUES (1, 1048576, 0)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO operation_target (operation_id, message_id, uid, previous) VALUES (1, 1048576, 7, 2)"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO operation_target (operation_id, message_id, uid, outcome) VALUES (1, 1048576, 7, 'maybe')"));
        Assert.Throws<SqliteException>(() => Execute("UPDATE operation_target SET result_uid = 3 WHERE uid = 5"));
        Assert.Throws<SqliteException>(() => Execute("INSERT INTO operation_target (operation_id, message_id, uid) VALUES (1, 99, 7)"));

        Execute("UPDATE operation_target SET outcome = 'applied', result_uid_validity = 9, result_uid = 3 WHERE uid = 5");
        Assert.Equal(["3"], Query("SELECT result_uid FROM operation_target WHERE uid = 5"));
    }

    [Fact]
    public void Deleting_the_account_deletes_its_operations_and_targets()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, NULL, NULL, 0, NULL)");
        Execute("INSERT INTO operation_target (operation_id, message_id, uid) VALUES (1, 1048576, 5)");

        Execute("DELETE FROM account WHERE id = 1");

        Assert.Empty(Query("SELECT id FROM operation"));
        Assert.Empty(Query("SELECT id FROM operation_target"));
        Assert.Equal(["1"], Query("SELECT id FROM operation_batch"));
    }

    [Fact]
    public void Deleting_the_account_also_deletes_operations_that_wait_for_a_move_to_be_bound()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'awaiting_destination', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, 40, NULL, 0, NULL)");
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'set_flag', 'pending', 2, NULL, 'seen', 1, NULL, NULL, NULL, 1, NULL, NULL, 0, NULL)");
        Execute("INSERT INTO operation_target (operation_id, message_id, previous) VALUES (2, 1048576, 0)");

        Execute("DELETE FROM account WHERE id = 1");

        Assert.Empty(Query("SELECT id FROM operation"));
    }

    [Fact]
    public void Deleting_a_move_deletes_the_operations_that_depend_on_it()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'done', 1, 7, NULL, NULL, NULL, 2, NULL, NULL, 40, NULL, 0, 5)");
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'set_flag', 'done', 2, 9, 'seen', 1, NULL, NULL, NULL, 1, NULL, NULL, 0, 6)");
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'set_flag', 'pending', 1, 7, 'flagged', 1, NULL, NULL, NULL, NULL, NULL, NULL, 0, NULL)");

        Execute("DELETE FROM operation WHERE id = 1");

        Assert.Equal(["3"], Query("SELECT id FROM operation"));
    }

    [Fact]
    public void Deleting_a_collection_keeps_finished_operations_but_refuses_while_an_unfinished_one_uses_it()
    {
        Execute($"INSERT INTO operation ({Columns}) VALUES (1, 1, 'move', 'pending', 1, 7, NULL, NULL, NULL, 3, NULL, NULL, NULL, NULL, 0, NULL)");

        Assert.Throws<SqliteException>(() => Execute("DELETE FROM folder WHERE id = 3"));

        Execute("UPDATE operation SET state = 'failed', finished_at = 5, error_reason = 'FolderMissing' WHERE id = 1");
        Execute("DELETE FROM folder WHERE id = 3");

        Assert.Equal(["failed"], Query("SELECT state FROM operation WHERE destination_id IS NULL"));
    }

    private void Execute(string sql)
    {
        using SqliteCommand command = _connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private List<string> Query(string sql)
    {
        using SqliteCommand command = _connection.CreateCommand();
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
