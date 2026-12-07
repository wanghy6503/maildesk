using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 讀取並驗證一個備份檔。開啟時驗證格式版本（較新的拒絕）、清單本身的雜湊、清單的結構、資料庫的 schema 版本（較新的拒絕），
/// 以及檔案中的項目恰好是清單列出的；<see cref="VerifyItems"/> 再逐一驗證每個項目的大小與雜湊。只讀取，不寫入任何東西。
/// </summary>
/// <remarks>
/// 開啟期間備份檔只允許其他程式讀取，不能被修改或刪除。驗證失敗一律以 <see cref="RestoreException"/> 表示。
/// 不是執行緒安全的。
/// </remarks>
internal sealed class BackupArchiveReader : IDisposable
{
    private const int CopyBufferSize = 81920;

    /// <summary>SQLite 資料庫檔案的開頭與標頭中使用者版本（schema 版本）的位置。</summary>
    private static readonly byte[] SqliteMagic = "SQLite format 3\0"u8.ToArray();
    private const int SqliteHeaderLength = 100;
    private const int SqliteUserVersionOffset = 60;

    private readonly FileStream _file;
    private readonly ZipArchive _archive;

    private BackupArchiveReader(FileStream file, ZipArchive archive, BackupManifest manifest)
    {
        _file = file;
        _archive = archive;
        Manifest = manifest;
    }

    public BackupManifest Manifest { get; }

    /// <summary>所有項目未壓縮的大小合計。</summary>
    public long ItemBytes => Manifest.Items.Sum(item => item.Size);

    /// <summary>備份檔的大小。</summary>
    public long FileBytes => _file.Length;

    /// <summary>
    /// 開啟備份檔並驗證清單。
    /// </summary>
    /// <param name="path">備份檔的完整路徑。</param>
    /// <param name="latestSchemaVersion">這個版本的應用程式支援的最新 schema 版本。</param>
    /// <exception cref="RestoreException">不是備份檔、格式或 schema 較新、清單損毀，或無法讀取。</exception>
    public static BackupArchiveReader Open(string path, int latestSchemaVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: CopyBufferSize, FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new RestoreException(RestoreFailure.Unreadable, "The backup file could not be opened.", innerException: exception);
        }

        ZipArchive? archive = null;
        try
        {
            try
            {
                archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            }
            catch (InvalidDataException exception)
            {
                // 以 ZIP 的項目標頭開始、卻讀不到結尾的目錄：是不完整（例如複製到一半）的備份檔，而不是別種檔案
                throw StartsLikeZip(file)
                    ? new RestoreException(RestoreFailure.Damaged, "The backup file is incomplete.", innerException: exception)
                    : new RestoreException(RestoreFailure.NotABackup, "The file is not a ZIP archive.", innerException: exception);
            }

            BackupManifest manifest = ReadManifest(archive, latestSchemaVersion);
            VerifyEntrySet(archive, manifest);
            return new BackupArchiveReader(file, archive, manifest);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            archive?.Dispose();
            file.Dispose();
            throw new RestoreException(RestoreFailure.Damaged, "The backup file could not be read.", innerException: exception);
        }
        catch
        {
            archive?.Dispose();
            file.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 逐一讀取每個項目，驗證大小與 SHA-256，並確認資料庫的標頭與清單的 schema 版本相同。
    /// </summary>
    /// <param name="progress">已驗證的位元組數（累計）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="RestoreException">任何一個項目不符（<see cref="RestoreFailure.Damaged"/>）。</exception>
    public void VerifyItems(Action<long>? progress, CancellationToken cancellationToken)
    {
        long done = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            foreach (BackupManifestItem item in Manifest.Items)
            {
                using Stream source = OpenItem(item);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[]? header = item.Path == BackupArchive.DatabaseEntry ? new byte[SqliteHeaderLength] : null;
                long length = 0;
                int read;
                while ((read = Read(source, buffer, item)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (header is not null && length < SqliteHeaderLength)
                    {
                        buffer.AsSpan(0, (int)Math.Min(read, SqliteHeaderLength - length)).CopyTo(header.AsSpan((int)length));
                    }

                    hasher.AppendData(buffer, 0, read);
                    length += read;
                    if (length > item.Size)
                    {
                        throw Damaged(item, "is longer than the manifest says");
                    }

                    done += read;
                    progress?.Invoke(done);
                }

                CheckHash(item, length, hasher.GetHashAndReset());
                if (header is not null)
                {
                    CheckDatabaseHeader(item, header, length);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 把一個項目複製到 <paramref name="destination"/>，同時驗證大小與 SHA-256（資料庫另外驗證標頭）。
    /// 驗證失敗時擲出例外，已寫入的內容由呼叫端刪除。
    /// </summary>
    /// <exception cref="RestoreException">項目不符（<see cref="RestoreFailure.Damaged"/>）。</exception>
    public async Task CopyItemAsync(BackupManifestItem item, Stream destination, Action<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(destination);
        await using Stream source = OpenItem(item);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[]? header = item.Path == BackupArchive.DatabaseEntry ? new byte[SqliteHeaderLength] : null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long length = 0;
            int read;
            while ((read = await ReadAsync(source, buffer, item, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (header is not null && length < SqliteHeaderLength)
                {
                    buffer.AsSpan(0, (int)Math.Min(read, SqliteHeaderLength - length)).CopyTo(header.AsSpan((int)length));
                }

                hasher.AppendData(buffer, 0, read);
                length += read;
                if (length > item.Size)
                {
                    throw Damaged(item, "is longer than the manifest says");
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                progress?.Invoke(read);
            }

            CheckHash(item, length, hasher.GetHashAndReset());
            if (header is not null)
            {
                CheckDatabaseHeader(item, header, length);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 以一個限制長度的串流讀取項目：讀到超過清單的大小時擲出例外。呼叫端自己驗證雜湊（例如寫入內容檔案區時算出的雜湊）。
    /// </summary>
    public Stream OpenBounded(BackupManifestItem item, Action<long>? progress) => new BoundedStream(OpenItem(item), item, progress);

    /// <summary>轉成給介面的盤點。</summary>
    public BackupInspection ToInspection(string path) => new(
        path,
        Manifest.CreatedAt,
        Manifest.AppVersion,
        Manifest.SchemaVersion,
        Manifest.Scope,
        Manifest.Accounts,
        Manifest.Counts.ToCounts(),
        [.. Manifest.Outbox.Where(state => state.Count > 0)],
        Manifest.Items.Count(item => item.Path.StartsWith(BackupArchive.ContentPrefix, StringComparison.Ordinal)),
        Manifest.Counts.MissingContent);

    public void Dispose()
    {
        _archive.Dispose();
        _file.Dispose();
    }

    /// <summary>
    /// 例外訊息中的項目名稱：內容檔案以雜湊命名，只寫出前幾碼，與內容檔案區的日誌相同，足以對照問題又不留下完整的內容識別。
    /// 例外的 <see cref="RestoreException.Item"/> 仍是完整的路徑。
    /// </summary>
    internal static string Describe(string path) =>
        path.StartsWith(BackupArchive.ContentPrefix, StringComparison.Ordinal) && path.Length > BackupArchive.ContentPrefix.Length + 8
            ? path[..(BackupArchive.ContentPrefix.Length + 8)] + "..."
            : path;

    /// <summary>檔案以 ZIP 的本機項目標頭（PK\x03\x04）開始。</summary>
    private static bool StartsLikeZip(FileStream file)
    {
        Span<byte> signature = stackalloc byte[4];
        file.Seek(0, SeekOrigin.Begin);
        return file.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length
            && signature.SequenceEqual("PK\x03\x04"u8);
    }

    internal static RestoreException Damaged(BackupManifestItem item, string problem) =>
        new(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} {problem}.", item.Path);

    private static BackupManifest ReadManifest(ZipArchive archive, int latestSchemaVersion)
    {
        ZipArchiveEntry manifestEntry = archive.GetEntry(BackupArchive.ManifestEntry)
            ?? throw new RestoreException(RestoreFailure.NotABackup, "The archive has no backup manifest.");
        if (manifestEntry.Length > BackupArchive.MaxManifestBytes)
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest is too large.", BackupArchive.ManifestEntry);
        }

        byte[] bytes = ReadAll(manifestEntry, BackupArchive.MaxManifestBytes);
        using JsonDocument document = ParseDocument(bytes);

        // 格式版本先於其他任何檢查：較新的格式可能連清單本身的雜湊與結構都不同，應該說明「版本較新」而不是「已損毀」
        if (!document.RootElement.TryGetProperty("formatVersion", out JsonElement format) || !format.TryGetInt32(out int formatVersion) || formatVersion < 1)
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest has no valid format version.", BackupArchive.ManifestEntry);
        }

        if (formatVersion > BackupArchive.FormatVersion)
        {
            throw new RestoreException(RestoreFailure.NewerFormat, $"The backup format version {formatVersion} is newer than the supported version {BackupArchive.FormatVersion}.");
        }

        // 同一個格式中先驗證清單的雜湊，再相信清單中的任何數值：一個位元組的損毀不會被說成「資料庫的版本較新」
        ZipArchiveEntry checksumEntry = archive.GetEntry(BackupArchive.ChecksumEntry)
            ?? throw new RestoreException(RestoreFailure.Damaged, "The backup manifest checksum is missing.", BackupArchive.ChecksumEntry);
        string expected = Encoding.ASCII.GetString(ReadAll(checksumEntry, 256)).Trim();
        if (!string.Equals(expected, Convert.ToHexStringLower(SHA256.HashData(bytes)), StringComparison.Ordinal))
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest does not match its checksum.", BackupArchive.ManifestEntry);
        }

        // 較新的 schema 可能帶著這個版本不認得的值（例如新的狀態），在完整解讀清單之前先說明「版本較新」
        if (document.RootElement.TryGetProperty("schemaVersion", out JsonElement schema) && schema.TryGetInt32(out int schemaVersion) && schemaVersion > latestSchemaVersion)
        {
            throw new RestoreException(RestoreFailure.NewerSchema, $"The backed up mail database has schema version {schemaVersion}; this build supports up to {latestSchemaVersion}.");
        }

        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(bytes, BackupArchive.Json);
        }
        catch (JsonException exception)
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest could not be read.", BackupArchive.ManifestEntry, exception);
        }

        if (manifest is null || !IsValid(manifest, latestSchemaVersion))
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest is not valid.", BackupArchive.ManifestEntry);
        }

        return manifest;
    }

    private static JsonDocument ParseDocument(byte[] bytes)
    {
        try
        {
            JsonDocument document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                throw new RestoreException(RestoreFailure.Damaged, "The backup manifest is not a JSON object.", BackupArchive.ManifestEntry);
            }

            return document;
        }
        catch (JsonException exception)
        {
            throw new RestoreException(RestoreFailure.Damaged, "The backup manifest is not valid JSON.", BackupArchive.ManifestEntry, exception);
        }
    }

    private static bool IsValid(BackupManifest manifest, int latestSchemaVersion)
    {
        if (manifest.FormatVersion != BackupArchive.FormatVersion
            || manifest.SchemaVersion < 1
            || manifest.SchemaVersion > latestSchemaVersion
            || !Enum.IsDefined(manifest.Scope)
            || manifest.Items is null
            || manifest.Counts is null
            || manifest.Accounts is null
            || manifest.Outbox is null
            || manifest.MissingContent is null
            || manifest.AppVersion is null)
        {
            return false;
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (BackupManifestItem item in manifest.Items)
        {
            // 大小合計不能溢位：之後以它計算進度
            if (item is null
                || item.Path is null
                || !ContentHash.TryParse(item.Sha256, out _)
                || item.Size < 0
                || item.Size > long.MaxValue - total
                || !BackupArchive.IsValidItemPath(item.Path, item.Sha256)
                || !paths.Add(item.Path))
            {
                return false;
            }

            total += item.Size;
        }

        return paths.Contains(BackupArchive.DatabaseEntry)
            && manifest.Accounts.All(account => account is { DisplayName: not null, Address: not null })
            && manifest.Outbox.All(state => state is not null && Enum.IsDefined(state.State) && state.Count >= 0);
    }

    /// <summary>檔案中的項目恰好是清單列出的加上清單本身與它的雜湊；缺少或多出都表示檔案被改動。</summary>
    private static void VerifyEntrySet(ZipArchive archive, BackupManifest manifest)
    {
        var expected = new HashSet<string>(manifest.Items.Select(item => item.Path), StringComparer.Ordinal)
        {
            BackupArchive.ManifestEntry,
            BackupArchive.ChecksumEntry,
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (!expected.Contains(entry.FullName) || !seen.Add(entry.FullName))
            {
                throw new RestoreException(RestoreFailure.Damaged, "The backup file contains an item that is not in its manifest.");
            }
        }

        foreach (BackupManifestItem item in manifest.Items)
        {
            if (!seen.Contains(item.Path))
            {
                throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} is missing.", item.Path);
            }
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry, long limit)
    {
        using Stream stream = entry.Open();
        using var buffer = new MemoryStream();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(entry.FullName)} is too large.", entry.FullName);
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return buffer.ToArray();
    }

    private static void CheckHash(BackupManifestItem item, long length, byte[] digest)
    {
        if (length != item.Size)
        {
            throw Damaged(item, "has a different size than the manifest says");
        }

        if (!string.Equals(Convert.ToHexStringLower(digest), item.Sha256, StringComparison.Ordinal))
        {
            throw Damaged(item, "does not match its SHA-256 in the manifest");
        }
    }

    /// <summary>資料庫必須是 SQLite 的檔案，標頭中的使用者版本（schema 版本）與清單相同。</summary>
    private void CheckDatabaseHeader(BackupManifestItem item, byte[] header, long length)
    {
        if (length < SqliteHeaderLength || !header.AsSpan(0, SqliteMagic.Length).SequenceEqual(SqliteMagic))
        {
            throw Damaged(item, "is not a SQLite database");
        }

        int userVersion = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(SqliteUserVersionOffset, 4));
        if (userVersion != Manifest.SchemaVersion)
        {
            throw Damaged(item, "has a different schema version than the manifest says");
        }
    }

    private Stream OpenItem(BackupManifestItem item)
    {
        ZipArchiveEntry entry = _archive.GetEntry(item.Path)
            ?? throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} is missing.", item.Path);
        try
        {
            return entry.Open();
        }
        catch (InvalidDataException exception)
        {
            throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} could not be read.", item.Path, exception);
        }
    }

    private static int Read(Stream source, byte[] buffer, BackupManifestItem item)
    {
        try
        {
            return source.Read(buffer, 0, buffer.Length);
        }
        catch (InvalidDataException exception)
        {
            throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} could not be read.", item.Path, exception);
        }
    }

    private static async Task<int> ReadAsync(Stream source, byte[] buffer, BackupManifestItem item, CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException exception)
        {
            throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} could not be read.", item.Path, exception);
        }
    }

    /// <summary>
    /// 只讀不寫、不能定位的串流：讀到超過清單的大小時擲出例外，讀取的位元組數經由 <paramref name="progress"/> 回報。
    /// 解壓縮失敗時同樣以「已損毀」表示。
    /// </summary>
    private sealed class BoundedStream(Stream inner, BackupManifestItem item, Action<long>? progress) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int read;
            try
            {
                read = inner.Read(buffer);
            }
            catch (InvalidDataException exception)
            {
                throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} could not be read.", item.Path, exception);
            }

            return Count(read);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            try
            {
                read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException exception)
            {
                throw new RestoreException(RestoreFailure.Damaged, $"The backup item {Describe(item.Path)} could not be read.", item.Path, exception);
            }

            return Count(read);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Count(int read)
        {
            _read += read;
            if (_read > item.Size)
            {
                throw Damaged(item, "is longer than the manifest says");
            }

            if (read > 0)
            {
                progress?.Invoke(read);
            }

            return read;
        }
    }
}
