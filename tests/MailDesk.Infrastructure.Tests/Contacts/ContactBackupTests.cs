using System.Runtime.Versioning;
using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Tests.Backup;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 備份只包含「這台電腦」的聯絡人、群組與成員、隱藏的位址：帳號同步的通訊錄（伺服器的快取）與待送出的變更不放進備份，
/// 盤點的聯絡人數只算「這台電腦」；帳號設定中通訊錄的區段保留，還原並重新登入後重新探索與同步。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ContactBackupTests : IAsyncLifetime
{
    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync(messages: 4);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Synced_address_books_and_unsent_changes_stay_out_of_the_backup_and_the_inventory()
    {
        using (SqliteConnection connection = _profile.OpenWrite())
        {
            connection.Execute("UPDATE account SET contacts_settings = '{\"enabled\":true,\"serviceUrl\":\"https://dav.example.com/\"}' WHERE id = 1");
            connection.Execute("INSERT INTO address_book (id, account_id, source, remote_id, name, created_at) VALUES (5, 1, 'carddav', 'https://dav.example.com/a/', 'Work', 0)");
            connection.Execute("INSERT INTO contact (id, address_book_id, remote_id, etag, raw, raw_format, fields, display_name, emails, created_at, modified_at) VALUES (50, 5, 'https://dav.example.com/a/1.vcf', '\"1\"', 'BEGIN:VCARD', 'vcard30', '{}', 'Synced', '[]', 0, 0)");
            connection.Execute("INSERT INTO contact_change (address_book_id, contact_id, kind, payload, title, created_at) VALUES (5, 50, 'update', '{}', 'Synced', 0)");
            connection.Execute("INSERT INTO contact_group (id, address_book_id, name, created_at, modified_at) VALUES (7, 1, 'Local Group', 0, 0)");
            connection.Execute("INSERT INTO contact_group_member (group_id, contact_id) SELECT 7, id FROM contact WHERE address_book_id = 1");
            connection.Execute("INSERT INTO contact_hidden (address, hidden_at) VALUES ('hidden@example.com', 0)");
        }

        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupInspection inspection = await _profile.Restore().InspectAsync(backup, cancellationToken: TestContext.Current.CancellationToken);
        string database = BackupInspector.ExtractDatabase(backup, _profile.PathIn("extracted.db"));

        Assert.Equal(1, inspection.Counts.Contacts);
        Assert.Equal("1", BackupInspector.Scalar(database, "SELECT count(*) FROM address_book"));
        Assert.Equal("1", BackupInspector.Scalar(database, "SELECT count(*) FROM contact"));
        Assert.Equal("0", BackupInspector.Scalar(database, "SELECT count(*) FROM contact_change"));
        Assert.Equal("Local Group", BackupInspector.Scalar(database, "SELECT name FROM contact_group"));
        Assert.Equal("1", BackupInspector.Scalar(database, "SELECT count(*) FROM contact_group_member"));
        Assert.Equal("1", BackupInspector.Scalar(database, "SELECT count(*) FROM contact_hidden"));
        Assert.Contains("\"enabled\":true", BackupInspector.Scalar(database, "SELECT contacts_settings FROM account WHERE id = 1"), StringComparison.Ordinal);
    }
}
