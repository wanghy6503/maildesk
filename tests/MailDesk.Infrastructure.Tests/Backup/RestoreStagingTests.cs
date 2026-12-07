using System.Runtime.Versioning;
using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Backup;

/// <summary>
/// 還原到目前的設定檔：只在目前的設定檔沒有使用者資料時提供；還原寫到暫存區，下一次啟動（在測試的資料夾中模擬啟動前的掛點）換入，
/// 成功時原有的檔案保留在 <c>before-restore-*</c>；換入途中失敗或上次換入中斷時恢復原有的檔案。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RestoreStagingTests : IAsyncLifetime
{
    private const string OriginalContact = "原本的聯絡人";
    private const string OriginalSettings = """{"version":1,"sections":{"appearance":{"theme":"light"}}}""";

    private BackupTestProfile _source = null!;
    private ProfileLayout _current = null!;
    private string _backup = null!;

    public async ValueTask InitializeAsync()
    {
        _source = await BackupTestProfile.CreateAsync(messages: 20);
        _backup = await _source.CreateBackupAsync(BackupScope.UserData);

        // 新電腦上剛開始使用的設定檔：沒有帳號，只有一位聯絡人、設定檔、一個內容檔案與一個機密
        _current = _source.CreateEmptyProfile("current");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _current.DatabaseFile, Pooling = false }.ToString()))
        {
            connection.Open();
            connection.Execute(
                "INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES (@name, '[\"old@example.com\"]', '[]', '', '', '', 0, 0)",
                new { name = OriginalContact });
        }

        await File.WriteAllTextAsync(_current.SettingsFile, OriginalSettings, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(_current.ContentDirectory, "ab"));
        await File.WriteAllTextAsync(Path.Combine(_current.ContentDirectory, "ab", "original-content"), "original", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(_current.SecretsDirectory);
        await File.WriteAllTextAsync(Path.Combine(_current.SecretsDirectory, "original.bin"), "encrypted", TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _source.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_current_profile_is_offered_only_while_it_has_no_accounts_drafts_outbox_or_local_archive()
    {
        Assert.False(await _source.Restore().CanRestoreIntoCurrentProfileAsync(TestContext.Current.CancellationToken));
        Assert.True(await WithCurrent(restore => restore.CanRestoreIntoCurrentProfileAsync(TestContext.Current.CancellationToken)));
        Assert.False(await WithCurrent(restore => restore.CanRestoreIntoCurrentProfileAsync(TestContext.Current.CancellationToken), new FixedLocalArchiveCounter(1)));
    }

    [Fact]
    public async Task A_profile_with_user_data_is_never_restored_into()
    {
        RestoreException refused = await Assert.ThrowsAsync<RestoreException>(() => _source.Restore().RestoreIntoCurrentProfileAsync(_backup, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(RestoreFailure.CurrentProfileNotEmpty, refused.Failure);
        Assert.False(Directory.Exists(RestoreStaging.StagingDirectory(_source.Profile)));
    }

    [Fact]
    public async Task The_staged_restore_is_swapped_in_at_the_next_start_and_the_original_files_are_kept()
    {
        await StageAsync();
        string staging = RestoreStaging.StagingDirectory(_current);
        Assert.True(File.Exists(Path.Combine(staging, RestoreStaging.CompleteMarkerFileName)));

        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(RestoreSwapStatus.Applied, outcome.Status);
        Assert.StartsWith(RestoreStaging.SetAsidePrefix, outcome.SetAsideFolder);
        string setAside = Path.Combine(_current.Root, outcome.SetAsideFolder!);
        Assert.False(Directory.Exists(staging));

        // 換入的是備份的資料
        Assert.Equal("2", BackupInspector.Scalar(_current.DatabaseFile, "SELECT count(*) FROM account"));
        Assert.Equal(_source.UserContent, BackupInspector.ContentFiles(_current.ContentDirectory));
        Assert.Equal(await File.ReadAllBytesAsync(_source.Profile.SettingsFile, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(_current.SettingsFile, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(_current.SecretsDirectory));

        // 原有的資料庫、內容檔案區、設定檔與機密都在保留的資料夾
        Assert.Equal(OriginalContact, BackupInspector.Scalar(Path.Combine(setAside, "mail.db"), "SELECT display_name FROM contact"));
        Assert.True(File.Exists(Path.Combine(setAside, "content", "ab", "original-content")));
        Assert.Equal(OriginalSettings, await File.ReadAllTextAsync(Path.Combine(setAside, "settings.json"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(setAside, "secrets", "original.bin")));
    }

    [Fact]
    public async Task A_failure_while_setting_the_original_files_aside_puts_everything_back()
    {
        await StageAsync();

        RestoreSwapOutcome outcome;
        using (new FileStream(_current.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);
        }

        Assert.Equal(RestoreSwapStatus.RolledBack, outcome.Status);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_failure_while_moving_the_restored_files_in_puts_everything_back()
    {
        await StageAsync();

        RestoreSwapOutcome outcome;
        using (new FileStream(Path.Combine(RestoreStaging.StagingDirectory(_current), "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);
        }

        Assert.Equal(RestoreSwapStatus.RolledBack, outcome.Status);

        // 被開著的檔案讓暫存區這次刪不完；它已經沒有完成標記，下一次啟動把它刪除，不再換入
        Assert.Equal(RestoreSwapStatus.Discarded, RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance).Status);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_swap_interrupted_by_a_crash_is_rolled_back_at_the_next_start()
    {
        await StageAsync();
        string staging = RestoreStaging.StagingDirectory(_current);
        const string folder = RestoreStaging.SetAsidePrefix + "20990101-0000";

        // 上次啟動在換入途中結束：日誌已寫入，原有的項目都已移開，資料庫已從暫存區搬進來，其餘還沒搬
        await File.WriteAllTextAsync(Path.Combine(staging, RestoreStaging.SwapJournalFileName), $$"""{"setAside":"{{folder}}"}""", TestContext.Current.CancellationToken);
        string setAside = Directory.CreateDirectory(Path.Combine(_current.Root, folder)).FullName;
        foreach (string item in new[] { "mail.db", "mail.db-wal", "mail.db-shm", "content", "settings.json", "secrets" })
        {
            Move(Path.Combine(_current.Root, item), Path.Combine(setAside, item));
        }

        File.Move(Path.Combine(staging, "mail.db"), _current.DatabaseFile);

        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(RestoreSwapStatus.RolledBack, outcome.Status);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task Putting_the_original_files_back_can_be_repeated_when_the_staging_area_could_not_be_deleted()
    {
        await StageAsync();
        string marker = Path.Combine(RestoreStaging.StagingDirectory(_current), RestoreStaging.CompleteMarkerFileName);

        // 完成標記被其他程式開著：換入的最後一步（刪除完成標記）失敗，恢復之後暫存區也刪不掉
        RestoreSwapOutcome first;
        using (new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            first = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);
        }

        Assert.Equal(RestoreSwapStatus.RolledBack, first.Status);
        Assert.True(File.Exists(marker));

        RestoreSwapOutcome second = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(RestoreSwapStatus.RolledBack, second.Status);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_staging_area_without_the_completion_marker_is_deleted_without_touching_the_profile()
    {
        await StageAsync();
        File.Delete(Path.Combine(RestoreStaging.StagingDirectory(_current), RestoreStaging.CompleteMarkerFileName));

        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(RestoreSwapStatus.Discarded, outcome.Status);
        AssertOriginalProfile();
    }

    [Fact]
    public void Nothing_happens_when_there_is_no_staging_area()
    {
        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Same(RestoreSwapOutcome.None, outcome);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_discarded_pending_restore_is_not_swapped_in()
    {
        await StageAsync();

        await WithCurrent(restore =>
        {
            restore.DiscardPendingRestore();
            return Task.FromResult(true);
        });

        Assert.Same(RestoreSwapOutcome.None, RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance));
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_restore_into_the_current_profile_that_fails_leaves_no_staging_area()
    {
        RestoreException failure = await Assert.ThrowsAsync<RestoreException>(() => WithCurrent(
            async restore =>
            {
                await restore.RestoreIntoCurrentProfileAsync(_backup, cancellationToken: TestContext.Current.CancellationToken);
                return true;
            },
            prepare: (_, _, _) => throw new InvalidOperationException("The preparation failed.")));

        Assert.Equal(RestoreFailure.Failed, failure.Failure);
        Assert.False(Directory.Exists(RestoreStaging.StagingDirectory(_current)));
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_restore_into_the_current_profile_whose_database_cannot_be_migrated_leaves_nothing_in_the_profile()
    {
        int older = StorageSchema.LatestVersion - 1;
        BackupTampering.Reseal(_backup, manifest => manifest["schemaVersion"] = older, database => BackupTampering.WithUserVersion(database, older));
        string[] backupsBefore = Directory.Exists(_current.BackupsDirectory) ? Directory.GetFiles(_current.BackupsDirectory) : [];

        RestoreException failure = await Assert.ThrowsAsync<RestoreException>(() => StageAsync());

        // 移轉前的備份寫在暫存區之中，隨暫存區刪除，不留在目前的設定檔的備份資料夾
        Assert.Equal(RestoreFailure.MigrationFailed, failure.Failure);
        Assert.Equal(backupsBefore, Directory.Exists(_current.BackupsDirectory) ? Directory.GetFiles(_current.BackupsDirectory) : []);
        AssertOriginalProfile();
    }

    [Fact]
    public async Task A_profile_that_gained_user_data_after_staging_is_not_swapped()
    {
        await StageAsync();

        // 暫存之後、重新啟動之前，使用者在這個設定檔新增了帳號
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _current.DatabaseFile, Pooling = false }.ToString()))
        {
            connection.Open();
            connection.Execute(
                "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('new@example.com', '新帳號', 1, 'imap', 0, 0)");
        }

        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(RestoreSwapStatus.Refused, outcome.Status);
        Assert.False(Directory.Exists(RestoreStaging.StagingDirectory(_current)));
        Assert.Equal("1", BackupInspector.Scalar(_current.DatabaseFile, "SELECT count(*) FROM account"));
        Assert.Equal(OriginalContact, BackupInspector.Scalar(_current.DatabaseFile, "SELECT display_name FROM contact"));
        Assert.Empty(Directory.EnumerateDirectories(_current.Root, RestoreStaging.SetAsidePrefix + "*"));
    }

    [Fact]
    public async Task A_finished_swap_is_kept_when_its_completion_did_not_reach_the_disk_but_the_restored_database_was_opened()
    {
        await StageAsync();
        RestoreSwapOutcome applied = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);
        Assert.Equal(RestoreSwapStatus.Applied, applied.Status);

        // 完成標記的刪除沒有寫進磁碟就當機：下次啟動時日誌與完成標記又出現，而應用程式已經以 WAL 開啟過換入的資料庫
        string staging = Directory.CreateDirectory(RestoreStaging.StagingDirectory(_current)).FullName;
        await File.WriteAllTextAsync(Path.Combine(staging, RestoreStaging.CompleteMarkerFileName), """{"items":["mail.db","content","settings.json"]}""", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(staging, RestoreStaging.SwapJournalFileName), $$"""{"setAside":"{{applied.SetAsideFolder}}"}""", TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(_current.DatabaseFile + "-shm", [], TestContext.Current.CancellationToken);

        RestoreSwapOutcome outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);

        Assert.Equal(new RestoreSwapOutcome(RestoreSwapStatus.Applied, applied.SetAsideFolder), outcome);
        Assert.False(Directory.Exists(staging));
        Assert.Equal("2", BackupInspector.Scalar(_current.DatabaseFile, "SELECT count(*) FROM account"));
        Assert.Equal(OriginalContact, BackupInspector.Scalar(Path.Combine(_current.Root, applied.SetAsideFolder!, "mail.db"), "SELECT display_name FROM contact"));
    }

    [Fact]
    public async Task An_incomplete_staging_area_that_cannot_be_deleted_does_not_stop_the_start()
    {
        string staging = Directory.CreateDirectory(RestoreStaging.StagingDirectory(_current)).FullName;
        string locked = Path.Combine(staging, "mail.db");
        await File.WriteAllTextAsync(locked, "half written", TestContext.Current.CancellationToken);

        RestoreSwapOutcome outcome;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            outcome = RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance);
        }

        Assert.Equal(RestoreSwapStatus.Discarded, outcome.Status);
        Assert.Equal(RestoreSwapStatus.Discarded, RestoreStaging.ApplyPending(_current, TimeProvider.System, NullLogger.Instance).Status);
        AssertOriginalProfile();
    }

    private async Task StageAsync() => await WithCurrent(async restore =>
    {
        await restore.RestoreIntoCurrentProfileAsync(_backup, cancellationToken: TestContext.Current.CancellationToken);
        return true;
    });

    /// <summary>
    /// 以目前的設定檔建立還原，完成後關閉它的資料庫連線：換入發生在下一次啟動，那時沒有任何程序開著原有的資料庫。
    /// </summary>
    private async Task<T> WithCurrent<T>(
        Func<RestoreService, Task<T>> action,
        ILocalArchiveMessageCounter? localArchive = null,
        Action<SqliteConnection, RestoreOrigin, DateTimeOffset>? prepare = null)
    {
        using var reader = new StorageReader(new StorageConnectionFactory(_current.DatabaseFile));
        return await action(BackupTestProfile.Restore(_current, reader, prepare ?? ((_, _, _) => { }), localArchive));
    }

    private void AssertOriginalProfile()
    {
        Assert.Equal(OriginalContact, BackupInspector.Scalar(_current.DatabaseFile, "SELECT display_name FROM contact"));
        Assert.Equal("0", BackupInspector.Scalar(_current.DatabaseFile, "SELECT count(*) FROM account"));
        Assert.True(File.Exists(Path.Combine(_current.ContentDirectory, "ab", "original-content")));
        Assert.Equal(OriginalSettings, File.ReadAllText(_current.SettingsFile));
        Assert.True(File.Exists(Path.Combine(_current.SecretsDirectory, "original.bin")));
        Assert.Empty(Directory.EnumerateDirectories(_current.Root, RestoreStaging.SetAsidePrefix + "*"));
        Assert.False(Directory.Exists(RestoreStaging.StagingDirectory(_current)));
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else if (File.Exists(from))
        {
            File.Move(from, to);
        }
    }
}
