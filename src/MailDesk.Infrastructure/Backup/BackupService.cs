using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailDesk.Core.Backup;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// <see cref="IBackupService"/> 的實作：線上備份取得資料庫的快照、在快照上清空衍生內容與 AI 結果快取並壓實、
/// 依快照中的參照收集內容檔案，寫成 ZIP 格式的備份檔，重新讀取驗證之後才改為正式的檔名。
/// </summary>
/// <remarks>
/// <para>
/// 備份只讀取設定檔、郵件資料庫與內容檔案區；機密的資料夾、日誌、暫存檔與其他任何檔案都不讀取，所以不可能進入備份。
/// 快照與壓實的資料庫寫在設定檔目錄的 <c>temp/backup-&lt;隨機&gt;</c>，結束時刪除；上次中斷留下的同類資料夾在下一次備份開始時刪除。
/// </para>
/// <para>日誌只記錄範圍、數量、位元組數與耗時，不記錄任何路徑與內容。</para>
/// </remarks>
public sealed partial class BackupService : IBackupService
{
    /// <summary>線上備份每一步預設複製的頁數（以 4 KB 的頁約 4 MB）。</summary>
    public const int DefaultSnapshotPagesPerStep = 1024;

    private const string ScratchPrefix = "backup-";
    private const string PartialSuffix = ".partial";
    private const int CopyBufferSize = 81920;

    private readonly ProfileLayout _profile;
    private readonly StorageConnectionFactory _connections;
    private readonly IStorageReader _reader;
    private readonly ContentStore _content;
    private readonly IReadOnlyList<IContentReferenceSource> _sources;
    private readonly ILocalArchiveMessageCounter? _localArchive;
    private readonly TimeProvider _time;
    private readonly string _appVersion;
    private readonly ILogger<BackupService> _logger;

    /// <param name="profile">設定檔目錄：設定檔、內容檔案區與暫存資料夾的位置。</param>
    /// <param name="connections">郵件資料庫的連線工廠；以它開啟線上備份的來源。</param>
    /// <param name="reader">郵件資料庫的讀取端（估計）。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="sources">所有參照內容檔案的來源；不可回收的來源參照的檔案是兩種範圍都包含的使用者資料。</param>
    /// <param name="localArchive">本機封存的郵件數的計算；沒有本機封存的功能時為 <see langword="null"/>。</param>
    /// <param name="timeProvider">清單的建立時間與建議的檔名。</param>
    /// <param name="appVersion">寫進清單的 MailDesk 版本。</param>
    /// <param name="logger">日誌。</param>
    public BackupService(
        ProfileLayout profile,
        StorageConnectionFactory connections,
        IStorageReader reader,
        ContentStore content,
        IEnumerable<IContentReferenceSource> sources,
        ILocalArchiveMessageCounter? localArchive,
        TimeProvider timeProvider,
        string appVersion,
        ILogger<BackupService> logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);
        ArgumentNullException.ThrowIfNull(logger);
        _sources = [.. sources];

        // 沒有任何來源時看起來沒有任何內容檔案；那只會是登錄遺漏，備份會悄悄少了草稿與待寄的附件
        if (_sources.Count == 0)
        {
            throw new ArgumentException("At least one content reference source is required.", nameof(sources));
        }

        _profile = profile;
        _connections = connections;
        _reader = reader;
        _content = content;
        _localArchive = localArchive;
        _time = timeProvider;
        _appVersion = appVersion;
        _logger = logger;
    }

    /// <summary>線上備份每一步複製的頁數；越小進度越細、取消越快，但總時間略長。</summary>
    public int SnapshotPagesPerStep { get; init; } = DefaultSnapshotPagesPerStep;

    public async Task<BackupEstimate> EstimateAsync(CancellationToken cancellationToken = default)
    {
        (BackupCounts counts, BackupContentReferences references, long databaseBytes) = await _reader.ReadAsync(
            (connection, transaction) => (
                BackupInventoryQueries.Counts(connection, transaction, _localArchive),
                BackupContent.ReadReferences(connection, transaction, _sources, skipCleared: true),
                DatabaseBytes(connection, transaction)),
            cancellationToken).ConfigureAwait(false);

        return await Task.Run(
            () =>
            {
                Dictionary<ContentHash, long> sizes = BackupContent.Sizes(_profile.ContentDirectory, cancellationToken);
                (int userFiles, long userBytes) = Sum(references.User, sizes);
                (int downloadedFiles, long downloadedBytes) = Sum(references.All.Where(hash => !references.User.Contains(hash)), sizes);
                return new BackupEstimate(counts, SettingsBytes(), databaseBytes, userFiles, userBytes, downloadedFiles, downloadedBytes);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public string SuggestFileName() => BackupNames.BackupFileName(_time.GetLocalNow());

    public Task<BackupResult> CreateAsync(BackupScope scope, string destinationPath, IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope), scope, null);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string destination = Path.GetFullPath(destinationPath);
        return Task.Run(() => Create(scope, destination, progress, cancellationToken), cancellationToken);
    }

    private BackupResult Create(BackupScope scope, string destination, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        // 在取得快照之前就確認目的地的資料夾存在，不讓使用者等完整個快照才知道選錯了位置
        if (!Directory.Exists(Path.GetDirectoryName(destination)))
        {
            BackupFailed(_logger, BackupFailure.Failed, null);
            throw new BackupException(BackupFailure.Failed, "The destination folder does not exist.");
        }

        long started = Stopwatch.GetTimestamp();
        string partial = destination + PartialSuffix;
        string? scratch = null;
        BackupStarted(_logger, scope);
        try
        {
            scratch = CreateScratchDirectory();
            string database = Path.Combine(scratch, BackupArchive.DatabaseEntry);
            BackupDatabaseSnapshot.Create(
                _connections,
                scratch,
                database,
                SnapshotPagesPerStep,
                (done, total) => progress?.Report(new BackupProgress(BackupStage.Snapshot, done, total)),
                cancellationToken);
            Snapshot snapshot = ReadSnapshot(database, scope);
            byte[]? settings = ReadSettings();
            BackupManifest manifest = WriteArchive(partial, scope, database, settings, snapshot, progress, cancellationToken);
            Verify(partial, progress, cancellationToken);

            // 驗證途中取消時不改為正式的檔名：目的地原有的檔案維持不變
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: true);

            long fileBytes = new FileInfo(destination).Length;
            int contentFiles = manifest.Items.Count(item => item.Path.StartsWith(BackupArchive.ContentPrefix, StringComparison.Ordinal));
            long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            BackupCompleted(_logger, scope, contentFiles, manifest.MissingContent.Count, fileBytes, elapsed);
            return new BackupResult(destination, fileBytes, scope, contentFiles, manifest.MissingContent.Count);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(partial);
            BackupCancelled(_logger, scope);
            throw;
        }
        catch (BackupException exception)
        {
            TryDeleteFile(partial);
            BackupFailed(_logger, exception.Failure, exception);
            throw;
        }
        catch (Exception exception) when (Classify(exception) is { } failure)
        {
            TryDeleteFile(partial);
            BackupFailed(_logger, failure, exception);
            throw new BackupException(failure, string.Create(CultureInfo.InvariantCulture, $"The backup could not be created ({failure})."), exception);
        }
        catch
        {
            TryDeleteFile(partial);
            throw;
        }
        finally
        {
            if (scratch is not null)
            {
                TryDeleteDirectory(scratch);
            }
        }
    }

    /// <summary>
    /// 在壓實後的快照上讀出 schema 版本、清單的數量與盤點資料，以及要包含的內容檔案（同一個讀取交易，與快照一致）；先做快速的完整性檢查。
    /// </summary>
    private Snapshot ReadSnapshot(string database, BackupScope scope)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        string check = Convert.ToString(Scalar(connection, transaction, "PRAGMA quick_check"), CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(check, "ok", StringComparison.Ordinal))
        {
            throw new BackupException(BackupFailure.Failed, "The database snapshot failed its integrity check.");
        }

        int schemaVersion = Convert.ToInt32(Scalar(connection, transaction, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        BackupCounts counts = BackupInventoryQueries.Counts(connection, transaction, _localArchive);
        IReadOnlyList<BackupAccount> accounts = BackupInventoryQueries.Accounts(connection, transaction);
        IReadOnlyList<BackupOutboxState> outbox = BackupInventoryQueries.Outbox(connection, transaction);

        // 衍生內容已經在快照上清空，它的來源不再參照任何檔案；同一個檔案也被其他來源參照時依那個來源決定
        BackupContentReferences references = BackupContent.ReadReferences(connection, transaction, _sources, skipCleared: false);
        if (references.Invalid > 0)
        {
            InvalidReferences(_logger, references.Invalid);
        }

        HashSet<ContentHash> content = scope == BackupScope.UserData ? references.User : references.All;
        transaction.Commit();
        return new Snapshot(schemaVersion, counts, accounts, outbox, [.. content.OrderBy(hash => hash.Value, StringComparer.Ordinal)]);
    }

    /// <summary>設定檔的內容；沒有設定檔時為 <see langword="null"/>。設定檔以取代的方式寫入，讀到的一定是某一次完整的內容。</summary>
    private byte[]? ReadSettings()
    {
        try
        {
            // 允許設定檔在讀取時被取代：寫入設定的一方不會因為備份正在讀取而失敗
            using var stream = new FileStream(_profile.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private BackupManifest WriteArchive(
        string partial,
        BackupScope scope,
        string database,
        byte[]? settings,
        Snapshot snapshot,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        Dictionary<ContentHash, long> sizes = BackupContent.Sizes(_profile.ContentDirectory, cancellationToken);
        long total = new FileInfo(database).Length + (settings?.Length ?? 0) + snapshot.Content.Sum(hash => sizes.GetValueOrDefault(hash));
        var counter = new BackupProgressCounter(total, (done, all) => progress?.Report(new BackupProgress(BackupStage.Writing, done, all)));
        DateTimeOffset createdAt = _time.GetUtcNow();
        var items = new List<BackupManifestItem>();
        var missing = new List<string>();
        BackupManifest manifest;

        using (var file = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None, CopyBufferSize))
        {
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                if (settings is not null)
                {
                    using var stream = new MemoryStream(settings, writable: false);
                    items.Add(WriteEntry(archive, BackupArchive.SettingsEntry, stream, createdAt, counter, cancellationToken));
                }

                using (var stream = new FileStream(database, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan))
                {
                    items.Add(WriteEntry(archive, BackupArchive.DatabaseEntry, stream, createdAt, counter, cancellationToken));
                }

                foreach (ContentHash hash in snapshot.Content)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (WriteContent(archive, hash, createdAt, counter, cancellationToken) is { } item)
                    {
                        items.Add(item);
                    }
                    else
                    {
                        missing.Add(hash.Value);
                    }
                }

                manifest = new BackupManifest
                {
                    FormatVersion = BackupArchive.FormatVersion,
                    CreatedAt = createdAt,
                    AppVersion = _appVersion,
                    SchemaVersion = snapshot.SchemaVersion,
                    Scope = scope,
                    Items = items,
                    Counts = BackupManifestCounts.From(snapshot.Counts, missing.Count),
                    Accounts = snapshot.Accounts,
                    Outbox = snapshot.Outbox,
                    MissingContent = missing,
                };
                byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, BackupArchive.Json);
                WriteBytes(archive, BackupArchive.ManifestEntry, manifestBytes, createdAt);
                WriteBytes(archive, BackupArchive.ChecksumEntry, Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(manifestBytes))), createdAt);
            }

            file.Flush(flushToDisk: true);
        }

        return manifest;
    }

    /// <summary>
    /// 寫入一個內容檔案。先完整讀一次確認內容與檔名的雜湊相同，才寫進備份：ZIP 的項目寫出之後就無法收回。
    /// 檔案在這段期間保持開啟，內容檔案區的回收無法刪除它。找不到、無法開啟或內容不符時傳回 <see langword="null"/>（記入清單，不中止）。
    /// </summary>
    private BackupManifestItem? WriteContent(ZipArchive archive, ContentHash hash, DateTimeOffset createdAt, BackupProgressCounter counter, CancellationToken cancellationToken)
    {
        Stream? stream;
        try
        {
            if (!_content.TryOpenRead(hash, out stream))
            {
                ContentMissing(_logger, hash.ToShortString());
                return null;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ContentUnreadable(_logger, hash.ToShortString(), exception.GetType().Name);
            return null;
        }

        using (stream)
        {
            if (Hash(stream, cancellationToken) != hash.Value)
            {
                ContentMismatch(_logger, hash.ToShortString());
                return null;
            }

            stream.Seek(0, SeekOrigin.Begin);
            return WriteEntry(archive, BackupArchive.ContentEntry(hash), stream, createdAt, counter, cancellationToken);
        }
    }

    private static BackupManifestItem WriteEntry(ZipArchive archive, string name, Stream source, DateTimeOffset createdAt, BackupProgressCounter counter, CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        entry.LastWriteTime = createdAt;
        using Stream target = entry.Open();
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long length = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
                target.Write(buffer, 0, read);
                length += read;
                counter.Add(read);
            }

            return new BackupManifestItem(name, length, Convert.ToHexStringLower(hasher.GetHashAndReset()));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void WriteBytes(ZipArchive archive, string name, byte[] bytes, DateTimeOffset createdAt)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        entry.LastWriteTime = createdAt;
        using Stream target = entry.Open();
        target.Write(bytes);
    }

    /// <summary>重新讀取寫好的整個檔案，以還原時相同的檢查驗證清單與每個項目。</summary>
    private static void Verify(string partial, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            using BackupArchiveReader reader = BackupArchiveReader.Open(partial, StorageSchema.LatestVersion);
            var counter = new BackupProgressCounter(reader.ItemBytes, (done, total) => progress?.Report(new BackupProgress(BackupStage.Verifying, done, total)));
            reader.VerifyItems(counter.Set, cancellationToken);
        }
        catch (RestoreException exception)
        {
            throw new BackupException(BackupFailure.VerificationFailed, "The written backup file did not verify.", exception);
        }
    }

    private static string Hash(Stream stream, CancellationToken cancellationToken)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
            }

            return Convert.ToHexStringLower(hasher.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static (int Files, long Bytes) Sum(IEnumerable<ContentHash> hashes, Dictionary<ContentHash, long> sizes)
    {
        int files = 0;
        long bytes = 0;
        foreach (ContentHash hash in hashes)
        {
            if (sizes.TryGetValue(hash, out long size))
            {
                files++;
                bytes += size;
            }
        }

        return (files, bytes);
    }

    /// <summary>扣掉空頁之後的資料庫大小。</summary>
    private static long DatabaseBytes(SqliteConnection connection, SqliteTransaction transaction)
    {
        long pages = Convert.ToInt64(Scalar(connection, transaction, "PRAGMA page_count"), CultureInfo.InvariantCulture);
        long free = Convert.ToInt64(Scalar(connection, transaction, "PRAGMA freelist_count"), CultureInfo.InvariantCulture);
        long pageSize = Convert.ToInt64(Scalar(connection, transaction, "PRAGMA page_size"), CultureInfo.InvariantCulture);
        return Math.Max(pages - free, 0) * pageSize;
    }

    private long SettingsBytes()
    {
        var file = new FileInfo(_profile.SettingsFile);
        return file.Exists ? file.Length : 0;
    }

    /// <summary>建立這次備份的暫存資料夾。同時只會有一個備份，所以同類的其他資料夾都是上次中斷留下的，一併刪除。</summary>
    private string CreateScratchDirectory()
    {
        string root = Path.Combine(_profile.Root, "temp");
        if (Directory.Exists(root))
        {
            foreach (string stale in Directory.EnumerateDirectories(root, ScratchPrefix + "*"))
            {
                TryDeleteDirectory(stale);
            }
        }

        string path = Path.Combine(root, ScratchPrefix + RandomNumberGenerator.GetHexString(16, lowercase: true));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>可以向使用者說明的失敗；其他的例外（程式錯誤）照原樣傳出。</summary>
    private static BackupFailure? Classify(Exception exception) => exception switch
    {
        UnauthorizedAccessException => BackupFailure.AccessDenied,
        IOException io when BackupFileErrors.IsDiskFull(io) => BackupFailure.DiskFull,
        SqliteException { SqliteErrorCode: 13 } => BackupFailure.DiskFull,
        IOException or SqliteException or InvalidDataException => BackupFailure.Failed,
        _ => null,
    };

    private static object? Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只由程式中的常數組成
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanupFailed(_logger, exception.GetType().Name);
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanupFailed(_logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Creating a {Scope} backup")]
    private static partial void BackupStarted(ILogger logger, BackupScope scope);

    [LoggerMessage(Level = LogLevel.Information, Message = "Created a {Scope} backup with {ContentFiles} content file(s) ({MissingContent} missing), {FileBytes} byte(s), in {ElapsedMilliseconds} ms")]
    private static partial void BackupCompleted(ILogger logger, BackupScope scope, int contentFiles, int missingContent, long fileBytes, long elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "The {Scope} backup was cancelled; its temporary file was deleted")]
    private static partial void BackupCancelled(ILogger logger, BackupScope scope);

    [LoggerMessage(Level = LogLevel.Error, Message = "The backup could not be created ({Failure}); its temporary file was deleted")]
    private static partial void BackupFailed(ILogger logger, BackupFailure failure, Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Content file {HashPrefix} is referenced but missing; it is listed as missing in the backup")]
    private static partial void ContentMissing(ILogger logger, string hashPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Content file {HashPrefix} could not be opened ({ErrorKind}); it is listed as missing in the backup")]
    private static partial void ContentUnreadable(ILogger logger, string hashPrefix, string errorKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Content file {HashPrefix} does not match its hash; it is listed as missing in the backup")]
    private static partial void ContentMismatch(ILogger logger, string hashPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Content reference sources returned {InvalidCount} value(s) that are not content hashes; they were ignored")]
    private static partial void InvalidReferences(ILogger logger, int invalidCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A temporary backup file or folder could not be deleted ({ErrorKind})")]
    private static partial void CleanupFailed(ILogger logger, string errorKind);

    /// <summary>壓實後的快照中讀出的內容。</summary>
    private sealed record Snapshot(
        int SchemaVersion,
        BackupCounts Counts,
        IReadOnlyList<BackupAccount> Accounts,
        IReadOnlyList<BackupOutboxState> Outbox,
        IReadOnlyList<ContentHash> Content);
}

/// <summary>檔案系統錯誤的分類。</summary>
internal static class BackupFileErrors
{
    private const int Win32Facility = unchecked((int)0x80070000);
    private const int DiskFull = 0x70;
    private const int HandleDiskFull = 0x27;

    /// <summary>磁碟空間不足（Windows 的錯誤碼）。</summary>
    public static bool IsDiskFull(IOException exception) =>
        (exception.HResult & unchecked((int)0xFFFF0000)) == Win32Facility && (exception.HResult & 0xFFFF) is DiskFull or HandleDiskFull;
}
