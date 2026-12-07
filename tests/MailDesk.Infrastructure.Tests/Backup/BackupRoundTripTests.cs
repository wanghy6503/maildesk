using System.Runtime.Versioning;
using System.Text;
using Dapper;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Backup;

/// <summary>
/// 備份與還原的往返：兩種範圍的備份還原到新資料夾之後，資料庫的使用者資料逐表相同（衍生內容與 AI 結果快取為空）、
/// 內容檔案依範圍完整而且雜湊正確；備份期間另一個執行緒持續寫入，備份仍是同一個時間點的一致快照。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BackupRoundTripTests : IAsyncLifetime
{
    private static readonly string[] ClearedTables = ["ai_result", "ai_result_source", "derived_content"];

    private BackupTestProfile _profile = null!;

    public async ValueTask InitializeAsync() => _profile = await BackupTestProfile.CreateAsync();

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(BackupScope.UserData)]
    [InlineData(BackupScope.FullSnapshot)]
    public async Task Restoring_a_backup_to_a_new_folder_reproduces_the_user_data_table_by_table_and_the_content_of_its_scope(BackupScope scope)
    {
        string backup = await _profile.CreateBackupAsync(scope);

        RestoredProfile restored = await _profile.Restore().RestoreToNewFolderAsync(backup, _profile.PathIn("restored"), cancellationToken: TestContext.Current.CancellationToken);

        ProfileLayout layout = ProfileLayout.Resolve(restored.ProfileDirectory);
        Dictionary<string, List<string>> original = BackupInspector.Tables(_profile.Profile.DatabaseFile);
        Dictionary<string, List<string>> copy = BackupInspector.Tables(layout.DatabaseFile);
        Assert.Equal(original.Keys.Order(StringComparer.Ordinal), copy.Keys.Order(StringComparer.Ordinal));
        foreach (string table in original.Keys.Except(ClearedTables))
        {
            Assert.True(original[table].SequenceEqual(copy[table]), $"Table {table} differs after the round trip.");
        }

        foreach (string table in ClearedTables)
        {
            Assert.NotEmpty(original[table]);
            Assert.Empty(copy[table]);
        }

        Assert.Equal("ok", BackupInspector.Scalar(layout.DatabaseFile, "PRAGMA integrity_check"));
        Assert.Equal(File.ReadAllBytes(_profile.Profile.SettingsFile), File.ReadAllBytes(layout.SettingsFile));
        Assert.Equal(["content", "mail.db", "settings.json"], Directory.EnumerateFileSystemEntries(layout.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        HashSet<string> content = BackupInspector.ContentFiles(layout.ContentDirectory);
        HashSet<string> downloaded = BackupInspector.References(_profile.Profile.DatabaseFile, [new MessagePartContentSource(), new RawMessageContentSource()], userOnly: false);
        Assert.NotEmpty(downloaded);
        if (scope == BackupScope.UserData)
        {
            Assert.Equal(_profile.UserContent, content);
        }
        else
        {
            Assert.Equal(_profile.UserContent.Union(downloaded).ToHashSet(StringComparer.Ordinal), content);
        }

        Assert.DoesNotContain(_profile.DerivedOnlyContent, content);
    }

    [Fact]
    public async Task A_backup_taken_while_another_thread_keeps_writing_is_one_consistent_snapshot()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var writer = new StorageWriter(_profile.Connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        int writes = 0;
        using var stop = new CancellationTokenSource();
        Task writing = Task.Run(
            async () =>
            {
                for (int ordinal = 1; !stop.IsCancellationRequested; ordinal++)
                {
                    StoredContent stored = await _profile.Content.WriteAsync(Encoding.UTF8.GetBytes($"附件 {ordinal} {Guid.NewGuid()}"), CancellationToken.None);
                    await writer.ExecuteAsync(
                        WritePriority.Interactive,
                        ChangeOrigin.LocalAction,
                        transaction => transaction.Connection.Execute(
                            """
                            INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, content_hash, source, state)
                            VALUES (@draft, @ordinal, 'added.txt', 'text/plain', @size, @hash, 'file', 'ready')
                            """,
                            new { draft = _profile.DraftId, ordinal, size = stored.Length, hash = stored.Hash.Value },
                            transaction.Transaction),
                        CancellationToken.None);
                    Interlocked.Increment(ref writes);
                }
            },
            CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref writes) >= 3, TimeSpan.FromSeconds(30)));

        // 資料庫中已提交的附件數：每次以新的讀取交易查詢，看得到查詢之前提交的所有寫入
        int Committed() => int.Parse(BackupInspector.Scalar(_profile.Profile.DatabaseFile, "SELECT count(*) FROM draft_attachment"), System.Globalization.CultureInfo.InvariantCulture);
        int atFirstStep = -1;
        int afterWaiting = -1;
        var progress = new SynchronousProgress<BackupProgress>(value =>
        {
            if (value.Stage != BackupStage.Snapshot)
            {
                return;
            }

            if (atFirstStep < 0)
            {
                atFirstStep = Committed();
            }

            // 線上備份做到一半時，等另一個執行緒再提交幾次寫入；備份必須不受影響地繼續，而不是重新開始或看到新的資料
            if (afterWaiting < 0 && value.CompletedBytes * 2 >= value.TotalBytes)
            {
                int target = Volatile.Read(ref writes) + 3;
                Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref writes) >= target, TimeSpan.FromSeconds(30)));
                afterWaiting = Committed();
            }
        });

        string destination = _profile.PathIn("during-writes.mdbackup");
        BackupResult result = await _profile.Backup(pagesPerStep: 1).CreateAsync(BackupScope.UserData, destination, progress, cancellationToken);
        await stop.CancelAsync();
        await writing;

        string database = BackupInspector.ExtractDatabase(destination, _profile.PathIn("extracted.db"));
        Assert.Equal("ok", BackupInspector.Scalar(database, "PRAGMA integrity_check"));

        // 快照停在第一步之前的時間點：備份開始前的寫入都在其中，之後才提交的寫入都不在其中（備份沒有因為其他連線的寫入而重新開始）
        int attachments = int.Parse(BackupInspector.Scalar(database, "SELECT count(*) FROM draft_attachment"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(attachments, 1 + 3, atFirstStep);
        Assert.True(afterWaiting > attachments, $"{afterWaiting} attachments were committed during the backup, {attachments} are in it.");

        HashSet<string> referenced = BackupInspector.References(database, _profile.Sources, userOnly: true);
        HashSet<string> included = [.. BackupInspector.Entries(destination).Keys.Where(name => name.StartsWith("content/", StringComparison.Ordinal)).Select(name => name["content/".Length..])];
        Assert.Equal(referenced, included);
        Assert.Equal(0, result.MissingContentFiles);
        Assert.Empty(BackupInspector.Manifest(destination)["missingContent"]!.AsArray());
    }

    [Fact]
    public async Task The_estimate_counts_the_data_and_sizes_each_scope_without_derived_content()
    {
        BackupEstimate estimate = await _profile.Backup().EstimateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new BackupCounts(Accounts: 2, Messages: 40, Drafts: 1, Outbox: 2, LocalSchedules: 2, Rules: 1, Templates: 1, Contacts: 1, LocalArchiveMessages: 0), estimate.Counts);
        Assert.Equal(_profile.UserContent.Count, estimate.UserContentFiles);
        Assert.Equal(_profile.UserContent.Sum(hash => new FileInfo(ContentPath(hash)).Length), estimate.UserContentBytes);
        HashSet<string> downloaded = BackupInspector.References(_profile.Profile.DatabaseFile, [new MessagePartContentSource(), new RawMessageContentSource()], userOnly: false);
        Assert.Equal(downloaded.Count, estimate.DownloadedContentFiles);
        Assert.Equal(downloaded.Sum(hash => new FileInfo(ContentPath(hash)).Length), estimate.DownloadedContentBytes);
        Assert.Equal(new FileInfo(_profile.Profile.SettingsFile).Length, estimate.SettingsBytes);
        Assert.True(estimate.DatabaseBytes > 0);
        Assert.Equal(estimate.SettingsBytes + estimate.DatabaseBytes + estimate.UserContentBytes, estimate.BytesFor(BackupScope.UserData));
        Assert.Equal(estimate.BytesFor(BackupScope.UserData) + estimate.DownloadedContentBytes, estimate.BytesFor(BackupScope.FullSnapshot));
        Assert.Equal(estimate.UserContentFiles + estimate.DownloadedContentFiles, estimate.ContentFilesFor(BackupScope.FullSnapshot));
    }

    [Fact]
    public async Task Inspecting_a_backup_lists_what_will_be_restored()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow.AddSeconds(-1);
        string backup = await _profile.CreateBackupAsync(BackupScope.FullSnapshot);
        var stages = new List<RestoreStage>();

        BackupInspection inspection = await _profile.Restore().InspectAsync(backup, new SynchronousProgress<RestoreProgress>(value => stages.Add(value.Stage)), TestContext.Current.CancellationToken);

        Assert.Equal(Path.GetFullPath(backup), inspection.FilePath);
        Assert.Equal(BackupScope.FullSnapshot, inspection.Scope);
        Assert.Equal(BackupTestProfile.AppVersion, inspection.AppVersion);
        Assert.Equal(StorageSchema.LatestVersion, inspection.SchemaVersion);
        Assert.InRange(inspection.CreatedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(new RestoreOrigin(inspection.CreatedAt, BackupScope.FullSnapshot, BackupTestProfile.AppVersion), inspection.Origin);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _profile.Profile.DatabaseFile, Pooling = false }.ToString()))
        {
            connection.Open();
            Assert.Equal(
                connection.Query<(string, string)>("SELECT display_name, address FROM account ORDER BY sort_order, id").Select(row => new BackupAccount(row.Item1, row.Item2)),
                inspection.Accounts);
        }

        Assert.Equal(new BackupCounts(2, 40, 1, 2, 2, 1, 1, 1, 0), inspection.Counts);
        Assert.Equal([new BackupOutboxState(SubmissionState.Scheduled, 1), new BackupOutboxState(SubmissionState.Queued, 1)], inspection.Outbox);
        Assert.Equal(BackupInspector.Entries(backup).Keys.Count(name => name.StartsWith("content/", StringComparison.Ordinal)), inspection.ContentFiles);
        Assert.Equal(0, inspection.MissingContentFiles);
        Assert.NotEmpty(stages);
        Assert.All(stages, stage => Assert.Equal(RestoreStage.Verifying, stage));
    }

    [Fact]
    public async Task Content_files_that_are_missing_or_do_not_match_their_hash_are_listed_and_the_backup_still_completes()
    {
        string[] user = [.. _profile.UserContent.Order(StringComparer.Ordinal)];
        File.Delete(ContentPath(user[0]));
        await File.WriteAllBytesAsync(ContentPath(user[1]), "changed outside MailDesk"u8.ToArray(), TestContext.Current.CancellationToken);
        string destination = _profile.PathIn("missing.mdbackup");

        BackupResult result = await _profile.Backup().CreateAsync(BackupScope.UserData, destination, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.MissingContentFiles);
        Assert.Equal(user.Length - 2, result.ContentFiles);
        Assert.Equal(
            user.Take(2).Order(StringComparer.Ordinal),
            BackupInspector.Manifest(destination)["missingContent"]!.AsArray().Select(node => (string)node!).Order(StringComparer.Ordinal));
        Dictionary<string, byte[]> entries = BackupInspector.Entries(destination);
        Assert.DoesNotContain("content/" + user[0], entries.Keys);
        Assert.DoesNotContain("content/" + user[1], entries.Keys);
        Assert.Contains("content/" + user[2], entries.Keys);
        BackupInspection inspection = await _profile.Restore().InspectAsync(destination, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, inspection.MissingContentFiles);
    }

    [Fact]
    public async Task Restoring_passes_the_backup_origin_to_the_preparation_step_on_the_migrated_database()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);
        BackupInspection inspection = await _profile.Restore().InspectAsync(backup, cancellationToken: TestContext.Current.CancellationToken);
        string target = _profile.PathIn("restored");
        var calls = new List<(RestoreOrigin Origin, DateTimeOffset RestoredAt, int Version, long ForeignKeys, string Database, bool Published)>();
        DateTimeOffset before = DateTimeOffset.UtcNow.AddSeconds(-1);

        await _profile.Restore((connection, origin, restoredAt) => calls.Add((
            origin,
            restoredAt,
            connection.ExecuteScalar<int>("PRAGMA user_version"),
            connection.ExecuteScalar<long>("PRAGMA foreign_keys"),
            Path.GetFileName(connection.DataSource),
            File.Exists(Path.Combine(target, "mail.db"))))).RestoreToNewFolderAsync(backup, target, cancellationToken: TestContext.Current.CancellationToken);

        (RestoreOrigin origin, DateTimeOffset restoredAt, int version, long foreignKeys, string database, bool published) = Assert.Single(calls);
        Assert.Equal(inspection.Origin, origin);
        Assert.InRange(restoredAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(StorageSchema.LatestVersion, version);
        Assert.Equal(1, foreignKeys);

        // 準備完成之前資料庫還不是正式的名稱：途中中斷時資料夾裡沒有可以被開啟的郵件資料庫
        Assert.Equal("mail.db.restoring", database);
        Assert.False(published);
        Assert.True(File.Exists(Path.Combine(target, "mail.db")));
        Assert.False(File.Exists(Path.Combine(target, "mail.db.restoring")));
    }

    [Fact]
    public async Task Restoring_with_the_product_preparation_step_produces_a_database_that_passes_the_integrity_check()
    {
        string backup = await _profile.CreateBackupAsync(BackupScope.UserData);

        RestoredProfile restored = await BackupTestProfile.Restore(_profile.Profile, _profile.Reader, prepare: null)
            .RestoreToNewFolderAsync(backup, _profile.PathIn("restored"), cancellationToken: TestContext.Current.CancellationToken);

        string database = ProfileLayout.Resolve(restored.ProfileDirectory).DatabaseFile;
        Assert.Equal("ok", BackupInspector.Scalar(database, "PRAGMA integrity_check"));
        Assert.Equal(StorageSchema.LatestVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), BackupInspector.Scalar(database, "PRAGMA user_version"));
        Assert.False(File.Exists(database + "-wal"));
    }

    [Fact]
    public async Task The_local_archive_count_comes_from_the_registered_counter()
    {
        string destination = _profile.PathIn("archive.mdbackup");

        await _profile.Backup(localArchive: new FixedLocalArchiveCounter(7)).CreateAsync(BackupScope.UserData, destination, cancellationToken: TestContext.Current.CancellationToken);

        BackupInspection inspection = await _profile.Restore().InspectAsync(destination, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(7, inspection.Counts.LocalArchiveMessages);
    }

    private string ContentPath(string hash) => Path.Combine(_profile.Profile.ContentDirectory, hash[..2], hash);
}

/// <summary>在回報的執行緒上立即呼叫的進度，讓測試可以在備份的步驟之間做事。</summary>
internal sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

internal sealed class FixedLocalArchiveCounter(int count) : ILocalArchiveMessageCounter
{
    public int Count(SqliteConnection connection, SqliteTransaction transaction) => count;
}
