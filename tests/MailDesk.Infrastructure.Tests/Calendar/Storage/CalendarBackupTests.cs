using System.Runtime.Versioning;
using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Tests.Backup;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Calendar.Storage;

/// <summary>
/// 備份不包含同步的行事曆（伺服器的快取）、待送出的行事曆意圖（含事件的編輯）與要寄的邀請；帳號的行事曆同步設定隨帳號保留，還原之後重新同步。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CalendarBackupTests : IAsyncLifetime
{
    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync(messages: 4);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_backup_leaves_out_calendars_and_their_pending_intents_but_keeps_the_sync_setting()
    {
        using (SqliteConnection connection = _profile.OpenWrite())
        {
            long account = connection.ExecuteScalar<long>("SELECT min(id) FROM account");
            connection.Execute(
                "UPDATE account SET calendar_sync = '{\"version\":1,\"enabled\":true,\"serviceUrl\":\"https://dav.example.com/\"}' WHERE id = @Account",
                new { Account = account });
            long calendar = connection.ExecuteScalar<long>(
                "INSERT INTO calendar (account_id, href, name, is_read_only, ownership, sort_order, created_at) VALUES (@Account, 'https://dav.example.com/u/work/', 'Work', 0, 'mine', 0, 0) RETURNING id",
                new { Account = account });
            long resource = connection.ExecuteScalar<long>(
                "INSERT INTO calendar_resource (calendar_id, href, etag, uid, content, status, size, updated_at) VALUES (@Calendar, 'https://dav.example.com/u/work/a.ics', '\"1\"', 'a', 'x', 'readable', 1, 0) RETURNING id",
                new { Calendar = calendar });
            connection.Execute(
                "INSERT INTO calendar_event (resource_id, calendar_id, uid, start_time, end_time, status, transparency, span_start) VALUES (@Resource, @Calendar, 'a', 'D:2026-12-10', 'D:2026-12-11', 'confirmed', 'busy', 0)",
                new { Resource = resource, Calendar = calendar });
            connection.Execute(
                "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, created_at) VALUES (@Account, @Calendar, @Resource, 'answer', '{}', 'pending', 0)",
                new { Account = account, Calendar = calendar, Resource = resource });
            connection.Execute(
                "INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, state, created_at) VALUES (@Account, @Calendar, @Resource, 'edit', '{}', 'pending', 0)",
                new { Account = account, Calendar = calendar, Resource = resource });
            connection.Execute(
                "INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at) VALUES (@Account, 9, 'request', '[\"guest@example.org\"]', 'x', 's', 't', 'pending', 0)",
                new { Account = account });
        }

        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        RestoredProfile restored = await _profile.Restore().RestoreToNewFolderAsync(backup, _profile.PathIn("restored"), cancellationToken: TestContext.Current.CancellationToken);

        string database = ProfileLayout.Resolve(restored.ProfileDirectory).DatabaseFile;
        foreach (string table in new[] { "calendar", "calendar_resource", "calendar_event", "calendar_change", "calendar_invitation" })
        {
            Assert.Equal("0", BackupInspector.Scalar(database, "SELECT count(*) FROM " + table));
        }

        Assert.Equal("1", BackupInspector.Scalar(database, "SELECT count(*) FROM account WHERE calendar_sync LIKE '%\"enabled\":true%'"));
    }
}
