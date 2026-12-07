using System.Globalization;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// <see cref="IRestoreService"/> 的實作。還原的步驟：驗證備份檔的清單（不寫入任何東西）→ 把項目寫到目標並再次驗證雜湊
/// （內容檔案經由目標的內容檔案區寫入）→ 以移轉把資料庫升到目前的版本 → 呼叫還原資料庫的準備步驟建立還原後的暫停 →
/// 檢查資料庫的完整性並換回單一檔案的回復日誌。任何一步失敗都移除寫入的檔案。
/// </summary>
/// <remarks>日誌只記錄階段、結果的種類與數量，不記錄任何路徑與內容。</remarks>
public sealed partial class RestoreService : IRestoreService
{
    /// <summary>還原到新資料夾時，資料庫與設定檔在準備完成之前使用的名稱後綴。</summary>
    private const string PendingSuffix = ".restoring";

    /// <summary>還原在目標資料夾中可能寫入的項目（含資料庫的日誌檔與移轉前的備份）。</summary>
    private static readonly string[] WrittenItems =
    [
        "mail.db",
        "mail.db-wal",
        "mail.db-shm",
        "mail.db-journal",
        "mail.db" + PendingSuffix,
        "mail.db" + PendingSuffix + "-wal",
        "mail.db" + PendingSuffix + "-shm",
        "mail.db" + PendingSuffix + "-journal",
        "settings.json",
        "settings.json" + PendingSuffix,
        "content",
        "backups",
    ];

    private readonly ProfileLayout _profile;
    private readonly IStorageReader _reader;
    private readonly ILocalArchiveMessageCounter? _localArchive;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger<RestoreService> _logger;
    private readonly Action<SqliteConnection, RestoreOrigin, DateTimeOffset> _prepare;

    /// <param name="profile">目前的設定檔：判斷目標是否在其中、暫存區的位置。</param>
    /// <param name="reader">目前的郵件資料庫的讀取端：判斷目前的設定檔是否沒有使用者資料。</param>
    /// <param name="localArchive">本機封存的郵件數的計算；沒有本機封存的功能時為 <see langword="null"/>。</param>
    /// <param name="timeProvider">還原完成的時間與建議的資料夾名稱。</param>
    /// <param name="loggerFactory">日誌（含寫入目標時的內容檔案區與移轉）。</param>
    /// <param name="prepare">
    /// 資料庫移轉到目前的版本之後的準備步驟，在同一條寫入連線上呼叫一次；預設是 <see cref="RestoredDatabasePreparation.Apply"/>
    /// （建立還原後的暫停、讓未完成的寄送不會自動送出）。擲出例外時還原失敗。
    /// </param>
    public RestoreService(
        ProfileLayout profile,
        IStorageReader reader,
        ILocalArchiveMessageCounter? localArchive,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        Action<SqliteConnection, RestoreOrigin, DateTimeOffset>? prepare = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _profile = profile;
        _reader = reader;
        _localArchive = localArchive;
        _time = timeProvider;
        _loggers = loggerFactory;
        _logger = loggerFactory.CreateLogger<RestoreService>();
        _prepare = prepare ?? RestoredDatabasePreparation.Apply;
    }

    public Task<BackupInspection> InspectAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        return Task.Run(
            () =>
            {
                try
                {
                    string path = FullPath(backupPath);
                    using BackupArchiveReader reader = BackupArchiveReader.Open(path, StorageSchema.LatestVersion);
                    var counter = new BackupProgressCounter(reader.ItemBytes, (done, total) => progress?.Report(new RestoreProgress(RestoreStage.Verifying, done, total)));
                    reader.VerifyItems(counter.Set, cancellationToken);
                    BackupInspection inspection = reader.ToInspection(path);
                    InspectionPassed(_logger, inspection.Scope, inspection.SchemaVersion, inspection.ContentFiles, inspection.MissingContentFiles);
                    return inspection;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    InspectionFailed(_logger, RestoreFailure.Unreadable);
                    throw new RestoreException(RestoreFailure.Unreadable, "The backup file could not be read.", innerException: exception);
                }
                catch (RestoreException exception)
                {
                    InspectionFailed(_logger, exception.Failure);
                    throw;
                }
            },
            cancellationToken);
    }

    public async Task<bool> CanRestoreIntoCurrentProfileAsync(CancellationToken cancellationToken = default)
    {
        BackupCounts counts = await _reader.ReadAsync(
            (connection, transaction) => BackupInventoryQueries.Counts(connection, transaction, _localArchive),
            cancellationToken).ConfigureAwait(false);
        return counts.HasNoUserData;
    }

    public string SuggestNewProfileFolder()
    {
        string parent = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string name = BackupNames.RestoredFolderName(_time.GetLocalNow());
        string path = Path.Combine(parent, name);
        for (int suffix = 2; Directory.Exists(path) || File.Exists(path); suffix++)
        {
            path = Path.Combine(parent, string.Create(CultureInfo.InvariantCulture, $"{name}-{suffix}"));
        }

        return path;
    }

    public RestoreFailure? CheckTarget(string targetFolder)
    {
        ArgumentNullException.ThrowIfNull(targetFolder);
        if (string.IsNullOrWhiteSpace(targetFolder) || !TryFullPath(targetFolder, out string? target))
        {
            return RestoreFailure.TargetInvalid;
        }

        // 設定檔在磁碟的根目錄時，路徑本身就以分隔字元結尾
        string profile = Path.EndsInDirectorySeparator(_profile.Root) ? _profile.Root : _profile.Root + Path.DirectorySeparatorChar;
        if (string.Equals(target, _profile.Root, StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
        {
            return RestoreFailure.TargetInsideProfile;
        }

        try
        {
            return File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                ? RestoreFailure.TargetNotEmpty
                : null;
        }
        catch (UnauthorizedAccessException)
        {
            return RestoreFailure.AccessDenied;
        }
        catch (IOException)
        {
            return RestoreFailure.TargetInvalid;
        }
    }

    public Task<RestoredProfile> RestoreToNewFolderAsync(string backupPath, string targetFolder, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFolder);
        return Task.Run(
            async () =>
            {
                if (CheckTarget(targetFolder) is { } problem)
                {
                    RestoreFailed(_logger, problem);
                    throw new RestoreException(problem, "The restore target cannot be used.");
                }

                string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder));
                using BackupArchiveReader reader = OpenForRestore(backupPath);

                // 由這裡建立的最上層資料夾：失敗時從目標往上移除空的資料夾，最多到它為止
                string? created = null;
                for (string? folder = target; folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
                {
                    created = folder;
                }

                try
                {
                    Directory.CreateDirectory(target);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    RemoveTarget(target, created);
                    throw Translate(exception)!;
                }

                // 建立之後再確認一次是空的：檢查之後才有東西放進去時不寫入，也不移除任何東西
                if (Directory.EnumerateFileSystemEntries(target).Any())
                {
                    RestoreFailed(_logger, RestoreFailure.TargetNotEmpty);
                    throw new RestoreException(RestoreFailure.TargetNotEmpty, "The restore target is not empty.");
                }

                try
                {
                    ProfileLayout layout = ProfileLayout.Resolve(target);

                    // 資料庫與設定檔先以暫時的名稱寫入，準備完成（還原後的暫停已經建立）才改為正式的名稱：
                    // 還原途中程序被終止時，留下的資料夾沒有郵件資料庫，以它開啟只會是一個空的設定檔，不會在沒有暫停的資料上同步或寄送
                    string database = layout.DatabaseFile + PendingSuffix;
                    string settings = layout.SettingsFile + PendingSuffix;
                    await ExtractAsync(reader, database, settings, layout.ContentDirectory, progress, cancellationToken).ConfigureAwait(false);
                    Prepare(database, layout.BackupsDirectory, reader.Manifest, progress, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(database, layout.DatabaseFile);
                    if (File.Exists(settings))
                    {
                        File.Move(settings, layout.SettingsFile);
                    }

                    RestoredToNewFolder(_logger, reader.Manifest.Scope, reader.Manifest.Items.Count);
                    return new RestoredProfile(layout.Root);
                }
                catch (Exception exception)
                {
                    RemoveTarget(target, created);
                    if (Translate(exception) is { } translated)
                    {
                        throw translated;
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public Task RestoreIntoCurrentProfileAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        return Task.Run(
            async () =>
            {
                if (!await CanRestoreIntoCurrentProfileAsync(cancellationToken).ConfigureAwait(false))
                {
                    RestoreFailed(_logger, RestoreFailure.CurrentProfileNotEmpty);
                    throw new RestoreException(RestoreFailure.CurrentProfileNotEmpty, "The current profile already has user data.");
                }

                using BackupArchiveReader reader = OpenForRestore(backupPath);
                string staging = RestoreStaging.StagingDirectory(_profile);
                try
                {
                    // 上一次沒有用到的暫存區（例如沒有重新啟動）由這次的取代
                    RestoreStaging.Delete(staging);
                    Directory.CreateDirectory(staging);
                    ProfileLayout layout = ProfileLayout.Resolve(staging);
                    await ExtractAsync(reader, layout.DatabaseFile, layout.SettingsFile, layout.ContentDirectory, progress, cancellationToken).ConfigureAwait(false);

                    // 移轉前的備份寫在暫存區之中、不換入：失敗或取消時隨暫存區刪除，也不佔用目前的設定檔自己的移轉前備份的保留份數
                    Prepare(layout.DatabaseFile, layout.BackupsDirectory, reader.Manifest, progress, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    RestoreStaging.MarkComplete(staging);
                    RestoreStaged(_logger, reader.Manifest.Scope, reader.Manifest.Items.Count);
                }
                catch (Exception exception)
                {
                    TryDeleteStaging(staging);
                    if (Translate(exception) is { } translated)
                    {
                        throw translated;
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public void DiscardPendingRestore() => TryDeleteStaging(RestoreStaging.StagingDirectory(_profile));

    private BackupArchiveReader OpenForRestore(string backupPath)
    {
        try
        {
            return BackupArchiveReader.Open(FullPath(backupPath), StorageSchema.LatestVersion);
        }
        catch (RestoreException exception)
        {
            RestoreFailed(_logger, exception.Failure);
            throw;
        }
    }

    /// <summary>寫入每個項目並再次驗證：資料庫與設定檔寫成新的檔案，內容檔案經由目標的內容檔案區寫入（以內容的雜湊定址）。</summary>
    private async Task ExtractAsync(
        BackupArchiveReader reader,
        string databasePath,
        string settingsPath,
        string contentDirectory,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken)
    {
        var counter = new BackupProgressCounter(reader.ItemBytes, (done, total) => progress?.Report(new RestoreProgress(RestoreStage.Extracting, done, total)));
        var content = new ContentStore(contentDirectory, _loggers.CreateLogger<ContentStore>());
        foreach (BackupManifestItem item in reader.Manifest.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (item.Path)
            {
                case BackupArchive.DatabaseEntry:
                    await WriteFileAsync(reader, item, databasePath, counter, cancellationToken).ConfigureAwait(false);
                    break;
                case BackupArchive.SettingsEntry:
                    await WriteFileAsync(reader, item, settingsPath, counter, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    StoredContent stored;
                    await using (Stream source = reader.OpenBounded(item, counter.Add))
                    {
                        stored = await content.WriteAsync(source, cancellationToken).ConfigureAwait(false);
                    }

                    if (!string.Equals(stored.Hash.Value, item.Sha256, StringComparison.Ordinal) || stored.Length != item.Size)
                    {
                        throw BackupArchiveReader.Damaged(item, "does not match its SHA-256 in the manifest");
                    }

                    break;
            }
        }
    }

    private static async Task WriteFileAsync(BackupArchiveReader reader, BackupManifestItem item, string path, BackupProgressCounter counter, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, FileOptions.Asynchronous);
        await reader.CopyItemAsync(item, file, counter.Add, cancellationToken).ConfigureAwait(false);
        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 移轉、準備與完整性檢查。最後換回回復日誌：WAL 的內容寫回資料庫檔案，留下單一個完整的檔案，
    /// 暫存區換入時只需要搬這一個檔案；應用程式開啟它時再切換為 WAL。
    /// </summary>
    private void Prepare(string databasePath, string migrationBackups, BackupManifest manifest, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new RestoreProgress(RestoreStage.Migrating, 0, 0));
        var connections = new StorageConnectionFactory(databasePath);
        new MigrationRunner(connections, migrationBackups, StorageSchema.Migrations, _time, _loggers.CreateLogger<MigrationRunner>()).Migrate();

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new RestoreProgress(RestoreStage.Preparing, 0, 0));
        using SqliteConnection connection = connections.OpenWriteConnection();
        _prepare(connection, new RestoreOrigin(manifest.CreatedAt, manifest.Scope, manifest.AppVersion), _time.GetUtcNow());
        string check = Convert.ToString(Scalar(connection, "PRAGMA integrity_check"), CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(check, "ok", StringComparison.Ordinal))
        {
            throw new RestoreException(RestoreFailure.Damaged, "The restored mail database failed its integrity check.", BackupArchive.DatabaseEntry);
        }

        string mode = Convert.ToString(Scalar(connection, "PRAGMA journal_mode = DELETE"), CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The restored mail database could not leave WAL mode (journal mode is '{mode}').");
        }
    }

    /// <summary>
    /// 移除還原寫入的檔案：只移除還原寫入的項目，不碰其他程式在這段期間放進去的東西；再從目標往上移除由還原建立、而且已經空了的資料夾，
    /// 最多到 <paramref name="created"/> 為止。不以遞迴的方式刪除任何資料夾，即使判斷「由還原建立」時看錯（例如網路磁碟暫時無法連線），
    /// 也不會刪掉原本就有的內容。目標原本就存在時資料夾本身留下（回到還原之前的樣子）。
    /// </summary>
    private void RemoveTarget(string target, string? created)
    {
        try
        {
            foreach (string item in WrittenItems)
            {
                string path = Path.Combine(target, item);
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            for (string? folder = created is null ? null : target; folder is not null; folder = Path.GetDirectoryName(folder))
            {
                if (!Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    break;
                }

                Directory.Delete(folder);
                if (string.Equals(folder, created, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanupFailed(_logger, exception.GetType().Name);
        }
    }

    private void TryDeleteStaging(string staging)
    {
        try
        {
            RestoreStaging.Delete(staging);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanupFailed(_logger, exception.GetType().Name);
        }
    }

    /// <summary>
    /// 把失敗轉成還原例外：可以說明的原因各自對應，其他的（包含準備步驟擲出的）一律是 <see cref="RestoreFailure.Failed"/>，原本的例外保留為內部例外並記錄。
    /// 取消與已經是還原例外的保持原樣（傳回 <see langword="null"/>）。
    /// </summary>
    private RestoreException? Translate(Exception exception)
    {
        if (exception is RestoreException restore)
        {
            RestoreFailed(_logger, restore.Failure);
            return null;
        }

        if (exception is OperationCanceledException)
        {
            RestoreCancelled(_logger);
            return null;
        }

        RestoreFailure failure = exception switch
        {
            StorageMigrationException { Failure: StorageMigrationFailure.NewerVersion } => RestoreFailure.NewerSchema,
            StorageMigrationException => RestoreFailure.MigrationFailed,
            UnauthorizedAccessException => RestoreFailure.AccessDenied,
            IOException io when BackupFileErrors.IsDiskFull(io) => RestoreFailure.DiskFull,
            SqliteException { SqliteErrorCode: 13 } => RestoreFailure.DiskFull,
            InvalidDataException => RestoreFailure.Damaged,
            _ => RestoreFailure.Failed,
        };
        RestoreFailedWith(_logger, failure, exception);
        return new RestoreException(failure, string.Create(CultureInfo.InvariantCulture, $"The restore failed ({failure})."), innerException: exception);
    }


    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new RestoreException(RestoreFailure.Unreadable, "The backup file path is not valid.", innerException: exception);
        }
    }

    private static bool TryFullPath(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? fullPath)
    {
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullPath = null;
            return false;
        }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 只由程式中的常數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup verified for restore: {Scope}, schema version {SchemaVersion}, {ContentFiles} content file(s), {MissingContent} missing")]
    private static partial void InspectionPassed(ILogger logger, BackupScope scope, int schemaVersion, int contentFiles, int missingContent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The backup file did not pass the restore checks ({Failure})")]
    private static partial void InspectionFailed(ILogger logger, RestoreFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restored a {Scope} backup with {Items} item(s) to a new profile folder")]
    private static partial void RestoredToNewFolder(ILogger logger, BackupScope scope, int items);

    [LoggerMessage(Level = LogLevel.Information, Message = "Staged a {Scope} backup with {Items} item(s) to be swapped into this profile at the next start")]
    private static partial void RestoreStaged(ILogger logger, BackupScope scope, int items);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The restore failed ({Failure}); nothing was left behind")]
    private static partial void RestoreFailed(ILogger logger, RestoreFailure failure);

    [LoggerMessage(Level = LogLevel.Error, Message = "The restore failed ({Failure}); nothing was left behind")]
    private static partial void RestoreFailedWith(ILogger logger, RestoreFailure failure, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The restore was cancelled; nothing was left behind")]
    private static partial void RestoreCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Files written by a failed restore could not all be removed ({ErrorKind})")]
    private static partial void CleanupFailed(ILogger logger, string errorKind);
}
