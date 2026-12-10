using System.Runtime.Versioning;
using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Backup;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Calendar.Reminders;

/// <summary>
/// 提醒記錄的資料表：同一次發生的同一個觸發時間只有一列（不重複的事件也是）、稍後提醒一定有時刻，行事曆刪除時記錄跟著刪除。
/// </summary>
public sealed class CalendarAlarmSchemaTests
{
    private const string Account = "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)";

    private const string Calendar = "INSERT INTO calendar (account_id, href, name, is_read_only, ownership, sort_order, created_at) VALUES (1, 'https://dav.example.com/a/work/', 'Work', 0, 'mine', 0, 0)";

    private const string Fired = "INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (1, 'u1', 100, 'fired', 200, 300, 0)";

    [Theory]
    [InlineData(Fired)]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (1, 'u1', 100, 'snoozed', 200, 300, 0)")]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, snoozed_until, starts_at, ends_at, updated_at) VALUES (1, 'u2', 100, 'fired', 150, 200, 300, 0)")]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (1, 'u2', 100, 'dismissed', 200, 300, 0)")]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (1, '', 100, 'fired', 200, 300, 0)")]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (1, 'u2', 100, 'fired', 300, 200, 0)")]
    [InlineData("INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, starts_at, ends_at, updated_at) VALUES (9, 'u2', 100, 'fired', 200, 300, 0)")]
    public void Rows_that_break_an_invariant_are_rejected(string sql)
    {
        using SqliteConnection connection = OpenMigrated();
        connection.Execute(Account);
        connection.Execute(Calendar);
        connection.Execute(Fired);

        Assert.Throws<SqliteException>(() => connection.Execute(sql));
    }

    [Fact]
    public void Deleting_the_calendar_or_the_account_deletes_the_reminder_records()
    {
        using SqliteConnection connection = OpenMigrated();
        connection.Execute(Account);
        connection.Execute(Calendar);
        connection.Execute(Fired);

        connection.Execute("DELETE FROM calendar WHERE id = 1");
        Assert.Equal(0, connection.ExecuteScalar<long>("SELECT count(*) FROM calendar_alarm"));

        connection.Execute(Calendar.Replace("/work/", "/home/", StringComparison.Ordinal));
        connection.Execute(Fired.Replace("VALUES (1,", "VALUES (2,", StringComparison.Ordinal));
        connection.Execute("DELETE FROM account WHERE id = 1");
        Assert.Equal(0, connection.ExecuteScalar<long>("SELECT count(*) FROM calendar_alarm"));
    }

    private static SqliteConnection OpenMigrated()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("PRAGMA foreign_keys = ON");
        foreach (Migration migration in StorageSchema.Migrations)
        {
            connection.Execute(migration.Sql);
        }

        return connection;
    }
}

/// <summary>備份不包含提醒的記錄（它們隨行事曆一起被修剪）。</summary>
[SupportedOSPlatform("windows")]
public sealed class CalendarAlarmBackupTests : IAsyncLifetime
{
    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync(messages: 1);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_backup_leaves_out_the_reminder_records()
    {
        using (SqliteConnection connection = _profile.OpenWrite())
        {
            long account = connection.ExecuteScalar<long>("SELECT min(id) FROM account");
            long calendar = connection.ExecuteScalar<long>(
                "INSERT INTO calendar (account_id, href, name, is_read_only, ownership, sort_order, created_at) VALUES (@Account, 'https://dav.example.com/u/work/', 'Work', 0, 'mine', 0, 0) RETURNING id",
                new { Account = account });
            connection.Execute(
                "INSERT INTO calendar_alarm (calendar_id, uid, trigger_at, state, snoozed_until, starts_at, ends_at, updated_at) VALUES (@Calendar, 'a', 100, 'snoozed', 150, 200, 300, 0)",
                new { Calendar = calendar });
        }

        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        RestoredProfile restored = await _profile.Restore().RestoreToNewFolderAsync(backup, _profile.PathIn("restored"), cancellationToken: TestContext.Current.CancellationToken);

        string database = ProfileLayout.Resolve(restored.ProfileDirectory).DatabaseFile;
        Assert.Equal("0", BackupInspector.Scalar(database, "SELECT count(*) FROM calendar_alarm"));
    }
}
