using System.Globalization;
using System.Security.Cryptography;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 移轉只升不降、可重複執行；已有資料時先備份並只保留最近三份；版本較新、備份失敗或移轉失敗時
/// 擲出明確的例外，資料庫維持原本的版本與內容。
/// </summary>
public sealed class MigrationRunnerTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 1, 2, 3, TimeSpan.Zero);

    private static readonly Migration[] Steps =
    [
        new(1, "notes", "CREATE TABLE note (id INTEGER PRIMARY KEY, body TEXT NOT NULL) STRICT;"),
        new(2, "tags", "CREATE TABLE tag (id INTEGER PRIMARY KEY, name TEXT NOT NULL) STRICT;"),
        new(3, "note_tag", "ALTER TABLE note ADD COLUMN tag_id INTEGER REFERENCES tag (id);"),
        new(4, "note_index", "CREATE INDEX note_by_tag ON note (tag_id);"),
        new(5, "tag_index", "CREATE UNIQUE INDEX tag_by_name ON tag (name);"),
    ];

    private readonly StorageScratch _scratch = new();
    private readonly ManualTimeProvider _time = new(Start);

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void New_database_is_created_at_the_latest_version_without_a_backup()
    {
        MigrationResult result = _scratch.Runner(StorageSchema.Migrations, _time).Migrate();

        Assert.Equal(new MigrationResult(0, StorageSchema.LatestVersion, null), result);
        Assert.Equal(StorageSchema.LatestVersion, ReadVersion(_scratch.DatabasePath));
        Assert.Contains("account", Tables(_scratch.DatabasePath));
        Assert.False(Directory.Exists(_scratch.BackupsDirectory));
    }

    [Fact]
    public void Running_again_on_an_up_to_date_database_does_nothing()
    {
        _scratch.Runner(Steps[..2], _time).Migrate();
        InsertNote(_scratch.DatabasePath, "kept");
        byte[] before = Hash(_scratch.DatabasePath);

        MigrationResult again = _scratch.Runner(Steps[..2], _time).Migrate();

        Assert.Equal(new MigrationResult(2, 2, null), again);
        Assert.Equal(before, Hash(_scratch.DatabasePath));
        Assert.False(Directory.Exists(_scratch.BackupsDirectory));
    }

    [Fact]
    public void Database_with_data_is_backed_up_before_it_is_upgraded()
    {
        _scratch.Runner(Steps[..1], _time).Migrate();
        InsertNote(_scratch.DatabasePath, "before upgrade");

        MigrationResult result = _scratch.Runner(Steps[..3], _time).Migrate();

        string expected = Path.Combine(_scratch.BackupsDirectory, "mail-v1-20261203010203.db");
        Assert.Equal(new MigrationResult(1, 3, expected), result);
        Assert.Equal(3, ReadVersion(_scratch.DatabasePath));
        Assert.Contains("tag", Tables(_scratch.DatabasePath));
        Assert.Equal(1, ReadVersion(expected));
        Assert.Equal(["before upgrade"], Notes(expected));
        Assert.DoesNotContain("tag", Tables(expected));
        Assert.Equal([Path.GetFileName(expected)], BackupNames());
    }

    [Fact]
    public void Only_the_three_most_recent_backups_are_kept()
    {
        _scratch.Runner(Steps[..1], _time).Migrate();
        Directory.CreateDirectory(_scratch.BackupsDirectory);
        File.WriteAllText(Path.Combine(_scratch.BackupsDirectory, "notes.txt"), "not a backup");
        File.WriteAllText(Path.Combine(_scratch.BackupsDirectory, "mail-v9-29991231235959.db.partial"), "interrupted backup");

        for (int latest = 2; latest <= Steps.Length; latest++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            _scratch.Runner(Steps[..latest], _time).Migrate();
        }

        // 四次升級各留下一份備份，最舊的一份（v1）被刪除；其他檔案不受影響，中斷的暫存備份被清掉
        Assert.Equal(
            ["mail-v2-20261203010403.db", "mail-v3-20261203010503.db", "mail-v4-20261203010603.db", "notes.txt"],
            BackupNames());
        Assert.Equal(Steps.Length, ReadVersion(_scratch.DatabasePath));
    }

    [Fact]
    public void Newer_database_is_rejected_and_left_unchanged()
    {
        _scratch.Runner(Steps[..3], _time).Migrate();
        InsertNote(_scratch.DatabasePath, "from a newer build");
        byte[] before = Hash(_scratch.DatabasePath);

        StorageMigrationException exception = Assert.Throws<StorageMigrationException>(() => _scratch.Runner(Steps[..2], _time).Migrate());

        Assert.Equal(StorageMigrationFailure.NewerVersion, exception.Failure);
        Assert.Equal(3, exception.DatabaseVersion);
        Assert.Equal(2, exception.SupportedVersion);
        Assert.Equal(before, Hash(_scratch.DatabasePath));
        Assert.False(File.Exists(_scratch.WalPath));
        Assert.False(Directory.Exists(_scratch.BackupsDirectory));
    }

    [Fact]
    public void Failure_in_a_later_migration_rolls_back_every_migration_of_the_run()
    {
        _scratch.Runner(Steps[..1], _time).Migrate();
        InsertNote(_scratch.DatabasePath, "survives");
        Migration[] broken = [.. Steps[..2], new Migration(3, "broken", "CREATE TABLE extra (id INTEGER PRIMARY KEY); INSERT INTO missing_table VALUES (1);")];

        StorageMigrationException exception = Assert.Throws<StorageMigrationException>(() => _scratch.Runner(broken, _time).Migrate());

        Assert.Equal(StorageMigrationFailure.MigrationFailed, exception.Failure);
        Assert.Equal(1, exception.DatabaseVersion);
        Assert.IsType<SqliteException>(exception.InnerException);
        Assert.Equal(1, ReadVersion(_scratch.DatabasePath));
        Assert.DoesNotContain("tag", Tables(_scratch.DatabasePath));
        Assert.DoesNotContain("extra", Tables(_scratch.DatabasePath));
        Assert.Equal(["survives"], Notes(_scratch.DatabasePath));

        // 修正後的移轉可以重新執行
        Assert.Equal(3, _scratch.Runner(Steps[..3], _time).Migrate().CurrentVersion);
    }

    [Fact]
    public void Failed_backup_prevents_the_migration()
    {
        _scratch.Runner(Steps[..1], _time).Migrate();
        InsertNote(_scratch.DatabasePath, "untouched");

        // 備份資料夾的位置被一個檔案佔用，無法建立
        File.WriteAllText(_scratch.BackupsDirectory, "in the way");
        byte[] before = Hash(_scratch.DatabasePath);

        StorageMigrationException exception = Assert.Throws<StorageMigrationException>(() => _scratch.Runner(Steps[..2], _time).Migrate());

        Assert.Equal(StorageMigrationFailure.BackupFailed, exception.Failure);
        Assert.Equal(1, ReadVersion(_scratch.DatabasePath));
        Assert.DoesNotContain("tag", Tables(_scratch.DatabasePath));
        Assert.Equal(before, Hash(_scratch.DatabasePath));
    }

    [Fact]
    public void Migrations_must_be_numbered_from_one_without_gaps()
    {
        Assert.Throws<ArgumentException>(() => _scratch.Runner([Steps[0], Steps[2]], _time));
        Assert.Throws<ArgumentException>(() => _scratch.Runner([Steps[1]], _time));
    }

    private List<string> BackupNames() =>
        [.. Directory.EnumerateFiles(_scratch.BackupsDirectory).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    private static byte[] Hash(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static int ReadVersion(string path)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static List<string> Tables(string path)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table'";
        using SqliteDataReader reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static List<string> Notes(string path)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT body FROM note ORDER BY id";
        using SqliteDataReader reader = command.ExecuteReader();
        var bodies = new List<string>();
        while (reader.Read())
        {
            bodies.Add(reader.GetString(0));
        }

        return bodies;
    }

    private static void InsertNote(string path, string body)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO note (body) VALUES ($body)";
        command.Parameters.AddWithValue("$body", body);
        command.ExecuteNonQuery();
    }
}
