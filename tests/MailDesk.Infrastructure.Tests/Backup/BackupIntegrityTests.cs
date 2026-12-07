using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Tests.Backup;

/// <summary>
/// 備份檔的內容與完整性：不含機密與範圍以外的檔案；任何一個項目被改動或刪除、格式或 schema 較新時，檢查與還原都失敗，
/// 而且目標資料夾沒有被建立或已被完整移除；取消與途中的失敗不留下暫存檔或還原到一半的資料夾。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BackupIntegrityTests : IAsyncLifetime
{
    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync(messages: 20);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(BackupScope.UserData)]
    [InlineData(BackupScope.FullSnapshot)]
    public async Task No_item_of_a_backup_contains_a_secret_and_the_secret_store_is_not_in_it(BackupScope scope)
    {
        string secretFile = Path.Combine(_profile.Profile.SecretsDirectory, _profile.Secret.Value + ".bin");
        byte[] encrypted = await File.ReadAllBytesAsync(secretFile, TestContext.Current.CancellationToken);
        string backup = await _profile.CreateBackupAsync(scope);

        Dictionary<string, byte[]> entries = BackupInspector.Entries(backup);

        // 設定檔中有機密的參照：確認掃描的對象確實是含有參照的設定檔，「找不到機密」才有意義
        Assert.Contains(_profile.Secret.Value, Encoding.UTF8.GetString(entries["settings.json"]), StringComparison.Ordinal);
        Assert.DoesNotContain(entries.Keys, name => name.Contains("secret", StringComparison.OrdinalIgnoreCase));
        byte[][] forbidden = [Encoding.UTF8.GetBytes(_profile.SecretValue), Encoding.Unicode.GetBytes(_profile.SecretValue), encrypted];
        foreach ((string name, byte[] content) in entries.Append(new KeyValuePair<string, byte[]>("(the backup file)", await File.ReadAllBytesAsync(backup, TestContext.Current.CancellationToken))))
        {
            foreach (byte[] needle in forbidden)
            {
                Assert.False(content.AsSpan().IndexOf(needle) >= 0, $"{name} contains the secret.");
            }
        }
    }

    [Fact]
    public async Task Only_the_settings_the_database_snapshot_and_referenced_content_are_backed_up()
    {
        string marker = "excluded-" + Guid.NewGuid().ToString("N");
        string root = _profile.Profile.Root;
        string orphan = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(marker)));
        string[] excluded =
        [
            Path.Combine(root, "logs", "maildesk-20261207.log"),
            Path.Combine(root, "temp", "preview", "attachment.txt"),
            Path.Combine(root, "webview", "shell", "Local State"),
            Path.Combine(root, "backups", "mail-v1-20261201000000.db"),
            Path.Combine(root, "cache", "open", "0123456789abcdef", "report.txt"),
            Path.Combine(root, "settings.json.tmp"),
            Path.Combine(root, "settings.backup-20261201T000000000Z.json"),
            Path.Combine(root, "restore-staging", "settings.json"),
            Path.Combine(root, "before-restore-20261201-0000", "settings.json"),
            Path.Combine(root, "secrets", "note.txt"),
            Path.Combine(root, "content", "tmp", "leftover"),
            Path.Combine(root, "content", orphan[..2], orphan),
            Path.Combine(root, "unknown.txt"),
        ];
        foreach (string file in excluded)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, marker, TestContext.Current.CancellationToken);
        }

        string backup = await _profile.CreateBackupAsync(BackupScope.FullSnapshot);

        Dictionary<string, byte[]> entries = BackupInspector.Entries(backup);
        Assert.All(entries.Keys, name => Assert.True(
            name is "manifest.json" or "manifest.sha256" or "settings.json" or "mail.db"
            || (name.StartsWith("content/", StringComparison.Ordinal) && name.Length == "content/".Length + 64),
            name));
        Assert.DoesNotContain("content/" + orphan, entries.Keys);
        byte[] needle = Encoding.UTF8.GetBytes(marker);
        Assert.All(entries, entry => Assert.False(entry.Value.AsSpan().IndexOf(needle) >= 0, entry.Key));
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("manifest.sha256")]
    [InlineData("settings.json")]
    [InlineData("mail.db")]
    [InlineData("content")]
    public async Task Changing_one_byte_of_any_item_fails_the_check_and_leaves_no_target(string item)
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupTampering.FlipByte(backup, EntryName(backup, item));

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Theory]
    [InlineData("mail.db")]
    [InlineData("settings.json")]
    [InlineData("content")]
    [InlineData("manifest.sha256")]
    public async Task Removing_an_item_fails_the_check_and_leaves_no_target(string item)
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupTampering.Remove(backup, EntryName(backup, item));

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task An_item_that_is_not_in_the_manifest_fails_the_check()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        using (ZipArchive archive = ZipFile.Open(backup, ZipArchiveMode.Update))
        using (Stream extra = archive.CreateEntry("secrets/extra.bin").Open())
        {
            extra.Write("not listed"u8);
        }

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task A_backup_in_a_newer_format_is_rejected_without_writing_anything()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupTampering.Reseal(backup, manifest => manifest["formatVersion"] = 2);

        await AssertRejectedAsync(backup, RestoreFailure.NewerFormat);
    }

    [Fact]
    public async Task A_backup_of_a_newer_database_schema_is_rejected_without_writing_anything()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        int newer = StorageSchema.LatestVersion + 1;
        BackupTampering.Reseal(backup, manifest => manifest["schemaVersion"] = newer, database => BackupTampering.WithUserVersion(database, newer));

        await AssertRejectedAsync(backup, RestoreFailure.NewerSchema);
    }

    [Fact]
    public async Task A_database_whose_schema_version_differs_from_the_manifest_fails_the_check()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupTampering.Reseal(backup, _ => { }, database => BackupTampering.WithUserVersion(database, StorageSchema.LatestVersion - 1));

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task A_file_that_is_not_a_backup_is_rejected()
    {
        string notBackup = _profile.PathIn("notes.mdbackup");
        await File.WriteAllTextAsync(notBackup, "these are not the files you are looking for", TestContext.Current.CancellationToken);

        await AssertRejectedAsync(notBackup, RestoreFailure.NotABackup);
    }

    [Theory]
    [InlineData(BackupStage.Snapshot)]
    [InlineData(BackupStage.Writing)]
    [InlineData(BackupStage.Verifying)]
    public async Task Cancelling_a_backup_leaves_neither_the_backup_nor_a_temporary_file(BackupStage stage)
    {
        string destination = _profile.PathIn("cancelled.mdbackup");
        using var cancel = new CancellationTokenSource();
        var progress = new SynchronousProgress<BackupProgress>(value =>
        {
            if (value.Stage == stage)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _profile.Backup(pagesPerStep: 1).CreateAsync(BackupScope.FullSnapshot, destination, progress, cancel.Token));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.EnumerateFiles(_profile.Root, "*.partial"));
        Assert.Empty(ScratchFolders());
    }

    [Fact]
    public async Task A_backup_that_cannot_be_written_leaves_no_temporary_file()
    {
        string destination = Path.Combine(_profile.PathIn("missing-folder"), "backup.mdbackup");

        BackupException failure = await Assert.ThrowsAsync<BackupException>(() => _profile.Backup().CreateAsync(BackupScope.UserData, destination, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(BackupFailure.Failed, failure.Failure);
        Assert.False(Directory.Exists(_profile.PathIn("missing-folder")));
        Assert.Empty(ScratchFolders());
    }

    [Fact]
    public async Task An_existing_file_at_the_destination_is_replaced_only_after_the_new_backup_verifies()
    {
        string destination = _profile.PathIn("existing.mdbackup");
        await File.WriteAllTextAsync(destination, "the previous backup", TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource();
        var progress = new SynchronousProgress<BackupProgress>(value =>
        {
            if (value.Stage == BackupStage.Verifying)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _profile.Backup().CreateAsync(BackupScope.UserData, destination, progress, cancel.Token));
        Assert.Equal("the previous backup", await File.ReadAllTextAsync(destination, TestContext.Current.CancellationToken));

        BackupResult result = await _profile.Backup().CreateAsync(BackupScope.UserData, destination, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new FileInfo(destination).Length, result.FileBytes);
        Assert.Contains("manifest.json", BackupInspector.Entries(destination).Keys);
    }

    [Fact]
    public async Task Cancelling_a_restore_removes_the_target_folder()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.FullSnapshot);
        string target = _profile.PathIn(Path.Combine("new", "restored"));
        using var cancel = new CancellationTokenSource();
        var progress = new SynchronousProgress<RestoreProgress>(value =>
        {
            if (value.Stage == RestoreStage.Extracting)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _profile.Restore().RestoreToNewFolderAsync(backup, target, progress, cancel.Token));

        Assert.False(Directory.Exists(_profile.PathIn("new")));
    }

    [Fact]
    public async Task A_restore_that_fails_partway_removes_the_target_folder()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.FullSnapshot);
        string target = _profile.PathIn(Path.Combine("new", "restored"));

        RestoreException failure = await Assert.ThrowsAsync<RestoreException>(() => _profile.Restore((_, _, _) => throw new InvalidOperationException("The preparation failed."))
            .RestoreToNewFolderAsync(backup, target, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(RestoreFailure.Failed, failure.Failure);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
        Assert.False(Directory.Exists(_profile.PathIn("new")));
    }

    [Fact]
    public async Task A_database_that_cannot_be_migrated_fails_the_restore_and_leaves_no_target()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);

        // 標成較舊的版本：移轉會再套用一次最後一個移轉而失敗
        int older = StorageSchema.LatestVersion - 1;
        BackupTampering.Reseal(backup, manifest => manifest["schemaVersion"] = older, database => BackupTampering.WithUserVersion(database, older));
        string target = _profile.PathIn("restored");

        RestoreException failure = await Assert.ThrowsAsync<RestoreException>(() => _profile.Restore().RestoreToNewFolderAsync(backup, target, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(RestoreFailure.MigrationFailed, failure.Failure);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task A_truncated_backup_is_reported_as_damaged()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        byte[] bytes = await File.ReadAllBytesAsync(backup, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(backup, bytes[..(bytes.Length / 2)], TestContext.Current.CancellationToken);

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task A_changed_schema_version_in_the_manifest_is_reported_as_damaged_rather_than_newer()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        string newer = (StorageSchema.LatestVersion + 7).ToString(System.Globalization.CultureInfo.InvariantCulture);
        BackupTampering.Rewrite(backup, "manifest.json", bytes => Encoding.UTF8.GetBytes(System.Text.RegularExpressions.Regex.Replace(
            Encoding.UTF8.GetString(bytes),
            "\"schemaVersion\": \\d+",
            "\"schemaVersion\": " + newer)));

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task A_manifest_whose_item_sizes_overflow_is_damaged()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupTampering.Reseal(backup, manifest =>
        {
            foreach (System.Text.Json.Nodes.JsonNode? item in manifest["items"]!.AsArray())
            {
                item!["size"] = long.MaxValue;
            }
        });

        await AssertRejectedAsync(backup, RestoreFailure.Damaged);
    }

    [Fact]
    public async Task A_failed_restore_into_an_existing_empty_folder_removes_only_what_it_wrote()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.FullSnapshot);
        string target = Directory.CreateDirectory(_profile.PathIn("empty")).FullName;
        string other = Path.Combine(target, "other.txt");

        // 還原途中另一個程式在資料夾中放了檔案：失敗時只移除還原寫入的項目
        await Assert.ThrowsAsync<RestoreException>(() => _profile.Restore((_, _, _) =>
        {
            File.WriteAllText(other, "not from the restore");
            throw new InvalidOperationException("The preparation failed.");
        }).RestoreToNewFolderAsync(backup, target, cancellationToken: TestContext.Current.CancellationToken));

        Assert.True(Directory.Exists(target));
        Assert.Equal(["other.txt"], Directory.EnumerateFileSystemEntries(target).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Only_a_missing_or_empty_folder_outside_the_current_profile_is_accepted_as_the_target()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        string occupied = Directory.CreateDirectory(_profile.PathIn("occupied")).FullName;
        string existing = Path.Combine(occupied, "keep.txt");
        await File.WriteAllTextAsync(existing, "keep", TestContext.Current.CancellationToken);
        RestoreService restore = _profile.Restore();

        Assert.Null(restore.CheckTarget(_profile.PathIn("new")));
        Assert.Null(restore.CheckTarget(Directory.CreateDirectory(_profile.PathIn("empty")).FullName));
        Assert.Equal(RestoreFailure.TargetNotEmpty, restore.CheckTarget(occupied));
        Assert.Equal(RestoreFailure.TargetNotEmpty, restore.CheckTarget(existing));
        Assert.Equal(RestoreFailure.TargetInsideProfile, restore.CheckTarget(_profile.Profile.Root));
        Assert.Equal(RestoreFailure.TargetInsideProfile, restore.CheckTarget(Path.Combine(_profile.Profile.Root, "restored")));
        Assert.Equal(RestoreFailure.TargetInvalid, restore.CheckTarget("   "));

        RestoreException refused = await Assert.ThrowsAsync<RestoreException>(() => restore.RestoreToNewFolderAsync(backup, occupied, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(RestoreFailure.TargetNotEmpty, refused.Failure);
        Assert.Equal(["keep.txt"], Directory.EnumerateFileSystemEntries(occupied).Select(Path.GetFileName));
    }

    private async Task AssertRejectedAsync(string backup, RestoreFailure expected)
    {
        RestoreService restore = _profile.Restore();
        RestoreException inspected = await Assert.ThrowsAsync<RestoreException>(() => restore.InspectAsync(backup, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(expected, inspected.Failure);

        string target = _profile.PathIn(Path.Combine("targets", "restored"));
        RestoreException restored = await Assert.ThrowsAsync<RestoreException>(() => restore.RestoreToNewFolderAsync(backup, target, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(expected, restored.Failure);
        Assert.False(Directory.Exists(_profile.PathIn("targets")));
    }

    /// <summary>備份的暫存資料夾（設定檔目錄的 <c>temp/backup-*</c>）。</summary>
    private IEnumerable<string> ScratchFolders()
    {
        string temp = Path.Combine(_profile.Profile.Root, "temp");
        return Directory.Exists(temp) ? Directory.EnumerateDirectories(temp, "backup-*") : [];
    }

    private static string EntryName(string backup, string item) =>
        item == "content" ? BackupInspector.Entries(backup).Keys.Where(name => name.StartsWith("content/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).First() : item;
}
