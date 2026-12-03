using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage;

/// <summary>一次移轉的結果。</summary>
/// <param name="PreviousVersion">移轉之前的版本；新的資料庫是 0。</param>
/// <param name="CurrentVersion">移轉之後的版本。</param>
/// <param name="BackupPath">移轉前的備份；沒有套用移轉或原本沒有資料時沒有備份。</param>
public sealed record MigrationResult(int PreviousVersion, int CurrentVersion, string? BackupPath);

/// <summary>
/// 把郵件資料庫移轉到最新的 schema。版本記在 <c>PRAGMA user_version</c>，只升不降；
/// 必須在寫入者與讀取端開啟資料庫之前執行。
/// </summary>
/// <remarks>
/// 所有待套用的移轉與各自的版本更新在同一個交易中完成：任何一個失敗時全部回復，資料庫維持原本的版本與內容。
/// 已有資料的資料庫先以 <c>VACUUM INTO</c> 備份，只保留最近幾份；備份失敗時不移轉。
/// </remarks>
public sealed partial class MigrationRunner
{
    /// <summary>保留的移轉前備份數。</summary>
    public const int BackupsToKeep = 3;

    private const string PartialSuffix = ".partial";

    private readonly StorageConnectionFactory _connections;
    private readonly string _backupsDirectory;
    private readonly IReadOnlyList<Migration> _migrations;
    private readonly TimeProvider _time;
    private readonly ILogger<MigrationRunner> _logger;

    /// <param name="connections">郵件資料庫的連線工廠。</param>
    /// <param name="backupsDirectory">移轉前備份的資料夾；使用時才建立。</param>
    /// <param name="migrations">依版本排列、從 1 開始連續編號的移轉，產品中是 <see cref="StorageSchema.Migrations"/>。</param>
    /// <param name="timeProvider">備份檔名中的時間。</param>
    /// <param name="logger">日誌；記錄版本、備份與失敗，不記錄資料內容。</param>
    public MigrationRunner(
        StorageConnectionFactory connections,
        string backupsDirectory,
        IReadOnlyList<Migration> migrations,
        TimeProvider timeProvider,
        ILogger<MigrationRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupsDirectory);
        ArgumentNullException.ThrowIfNull(migrations);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        for (int index = 0; index < migrations.Count; index++)
        {
            if (migrations[index].Version != index + 1)
            {
                throw new ArgumentException("Migrations must be ordered by version and numbered from 1 without gaps.", nameof(migrations));
            }
        }

        _connections = connections;
        _backupsDirectory = Path.GetFullPath(backupsDirectory);
        _migrations = migrations;
        _time = timeProvider;
        _logger = logger;
    }

    /// <summary>這個應用程式支援的最新版本。</summary>
    public int LatestVersion => _migrations.Count == 0 ? 0 : _migrations[^1].Version;

    /// <summary>
    /// 套用所有尚未套用的移轉。已是最新版本時不做任何事；資料庫不存在時建立。
    /// </summary>
    /// <exception cref="StorageMigrationException">
    /// 資料庫的版本比支援的新、備份失敗，或移轉失敗；資料庫沒有被修改。
    /// </exception>
    public MigrationResult Migrate()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_connections.DatabasePath)!);

        // 先只讀出版本：較新版本的資料庫連日誌模式都不能動
        using SqliteConnection connection = _connections.OpenUnconfigured(SqliteOpenMode.ReadWriteCreate);
        int version = ReadVersion(connection);
        if (version > LatestVersion)
        {
            NewerDatabase(_logger, version, LatestVersion);
            throw new StorageMigrationException(
                StorageMigrationFailure.NewerVersion,
                version,
                LatestVersion,
                string.Create(CultureInfo.InvariantCulture, $"The mail database has schema version {version}; this build supports up to version {LatestVersion}."));
        }

        if (version == LatestVersion)
        {
            return new MigrationResult(version, version, null);
        }

        StorageConnectionFactory.Configure(connection);
        MigrationStarting(_logger, version, LatestVersion);
        string? backup = version > 0 ? Backup(connection, version) : null;
        Apply(connection, version);
        MigrationCompleted(_logger, version, LatestVersion);
        return new MigrationResult(version, LatestVersion, backup);
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 把移轉前的資料庫備份為 <c>mail-v&lt;原版本&gt;-&lt;UTC yyyyMMddHHmmss&gt;.db</c>。先寫到暫存名稱並寫到磁碟
    /// （<c>VACUUM INTO</c> 本身不保證資料已寫到磁碟），完整之後才改成正式的名稱：中斷的備份不會被當成一份有效的備份，
    /// 也就不會因為保留份數而擠掉較舊的完整備份。
    /// </summary>
    private string Backup(SqliteConnection connection, int version)
    {
        string stamp = _time.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(_backupsDirectory, string.Create(CultureInfo.InvariantCulture, $"mail-v{version}-{stamp}.db"));
        string partial = path + PartialSuffix;
        try
        {
            Directory.CreateDirectory(_backupsDirectory);
            foreach (string stale in Directory.EnumerateFiles(_backupsDirectory, "mail-v*" + PartialSuffix))
            {
                TryDelete(stale);
            }

            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "VACUUM INTO $path";
                command.Parameters.AddWithValue("$path", partial);
                command.ExecuteNonQuery();
            }

            using (var stream = new FileStream(partial, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                stream.Flush(flushToDisk: true);
            }

            // 同一秒內對同一版本的再次備份（前一次移轉失敗後立即重試）內容相同，可以取代
            File.Move(partial, path, overwrite: true);
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDelete(partial);
            BackupFailed(_logger, version, exception);
            throw new StorageMigrationException(
                StorageMigrationFailure.BackupFailed,
                version,
                LatestVersion,
                string.Create(CultureInfo.InvariantCulture, $"The mail database (schema version {version}) could not be backed up before migrating; it was not migrated."),
                exception);
        }

        BackupCreated(_logger, version, path);
        DeleteOldBackups();
        return path;
    }

    /// <summary>依檔名中的時間只保留最新的幾份；名稱不符合備份格式的檔案不碰。刪除失敗不影響移轉。</summary>
    private void DeleteOldBackups()
    {
        try
        {
            IEnumerable<string> old = Directory.EnumerateFiles(_backupsDirectory, "mail-v*")
                .Select(path => (Path: path, Name: BackupName().Match(Path.GetFileName(path))))
                .Where(backup => backup.Name.Success)
                .OrderByDescending(backup => backup.Name.Groups["stamp"].Value, StringComparer.Ordinal)
                .ThenByDescending(backup => int.Parse(backup.Name.Groups["version"].Value, CultureInfo.InvariantCulture))
                .Skip(BackupsToKeep)
                .Select(backup => backup.Path)
                .ToList();
            foreach (string path in old)
            {
                File.Delete(path);
                BackupDeleted(_logger, path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            BackupCleanupFailed(_logger, exception);
        }
    }

    private void Apply(SqliteConnection connection, int version)
    {
        Migration? current = null;
        try
        {
            using SqliteTransaction transaction = connection.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            foreach (Migration migration in _migrations.Where(migration => migration.Version > version))
            {
                current = migration;
                Execute(connection, transaction, migration.Sql);

                // PRAGMA 不接受參數；版本是程式中的整數，以不變文化格式化後直接放進敘述
                Execute(connection, transaction, string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {migration.Version}"));
            }

            transaction.Commit();
        }
        catch (SqliteException exception)
        {
            MigrationFailed(_logger, current?.Version ?? version, current?.Name ?? string.Empty, version, exception);
            throw new StorageMigrationException(
                StorageMigrationFailure.MigrationFailed,
                version,
                LatestVersion,
                string.Create(CultureInfo.InvariantCulture, $"Migration {current?.Version} ({current?.Name}) failed; the mail database stays at schema version {version}."),
                exception);
        }
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 移轉指令稿是組件內嵌的常數；版本號是程式中的整數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留下的暫存備份在下一次備份時刪除
        }
    }

    [GeneratedRegex(@"^mail-v(?<version>\d+)-(?<stamp>\d{14})\.db$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    [LoggerMessage(Level = LogLevel.Error, Message = "The mail database has schema version {Version}, newer than the supported version {SupportedVersion}; it was left untouched")]
    private static partial void NewerDatabase(ILogger logger, int version, int supportedVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Migrating the mail database from schema version {FromVersion} to {ToVersion}")]
    private static partial void MigrationStarting(ILogger logger, int fromVersion, int toVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mail database migrated from schema version {FromVersion} to {ToVersion}")]
    private static partial void MigrationCompleted(ILogger logger, int fromVersion, int toVersion);

    [LoggerMessage(Level = LogLevel.Error, Message = "Migration {MigrationVersion} ({MigrationName}) failed; the mail database stays at schema version {Version}")]
    private static partial void MigrationFailed(ILogger logger, int migrationVersion, string migrationName, int version, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mail database at schema version {Version} backed up to {BackupPath}")]
    private static partial void BackupCreated(ILogger logger, int version, string backupPath);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backing up the mail database at schema version {Version} failed; it was not migrated")]
    private static partial void BackupFailed(ILogger logger, int version, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Old mail database backup {BackupPath} deleted")]
    private static partial void BackupDeleted(ILogger logger, string backupPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Old mail database backups could not be deleted")]
    private static partial void BackupCleanupFailed(ILogger logger, Exception exception);
}
