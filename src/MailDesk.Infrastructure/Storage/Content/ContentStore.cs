using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Content;

/// <summary>寫入內容檔案區的結果。</summary>
/// <param name="Hash">內容的雜湊，也就是檔案的位址。</param>
/// <param name="Length">內容的位元組數。</param>
public readonly record struct StoredContent(ContentHash Hash, long Length);

/// <summary>一次清理或回收後刪除的結果。</summary>
/// <param name="DeletedFiles">刪除的檔案數，包含暫存檔。</param>
/// <param name="FreedBytes">刪除的檔案合計的位元組數。</param>
/// <param name="FailedDeletions">應該刪除但刪除失敗（例如正被讀取）的檔案數；它們留到下次清理。</param>
public readonly record struct ContentCleanupResult(int DeletedFiles, long FreedBytes, int FailedDeletions);

/// <summary>
/// 資料庫之外、以內容的 SHA-256 定址的檔案儲存：<c>&lt;根目錄&gt;/&lt;雜湊的前兩個字元&gt;/&lt;雜湊&gt;</c>。
/// 相同內容只存一份，檔案寫入後不再修改。
/// </summary>
/// <remarks>
/// <para>
/// 寫入先完成檔案、之後才由呼叫端的交易參照它，所以資料庫參照的檔案一定已經完整存在。
/// 反過來，寫入完成到參照提交之間的檔案沒有被任何來源參照，清理時要避開：
/// 本次啟動之後建立的檔案不在清理的範圍，本次執行期間寫入過（包含寫入時發現已經存在）的內容也不刪除。
/// </para>
/// <para>
/// 讀取的串流不允許刪除，所以正被讀取的檔案刪除會失敗，略過並留到下次清理。
/// 一個內容目錄同時只應由一個實例管理。
/// </para>
/// </remarks>
public sealed partial class ContentStore
{
    private const string TemporaryDirectoryName = "tmp";
    private const int CopyBufferSize = 81920;

    private readonly string _root;
    private readonly string _temporaryDirectory;
    private readonly ILogger<ContentStore> _logger;

    // 寫入的最後一步（關閉暫存檔、建立前置資料夾、改名或確認目的檔已存在、登記為本次寫入過）
    // 與任何刪除（暫存檔、內容檔案、空的前置資料夾）互斥。所以刪除不會碰到已關閉但還沒改名的暫存檔、
    // 不會刪掉剛建立還沒放入檔案的資料夾，也不會刪掉剛被確認存在、即將被呼叫端參照的檔案。
    private readonly Lock _gate = new();

    // 本次執行期間寫入過的內容（雜湊的前 8 個位元組）。呼叫端在寫入之後的交易才參照檔案，
    // 刪除時讀到的參照可能還不包含它，所以本次執行中一律不刪除這些內容，留給下次啟動的清理。
    // 只記前綴以節省記憶體：不同內容的前綴相同時，只是讓多餘的檔案留到下次清理。
    private readonly HashSet<ulong> _writtenThisRun = [];

    /// <param name="contentDirectory">內容檔案區的根目錄；使用時才建立。</param>
    /// <param name="logger">只記錄數量、雜湊的前幾碼與錯誤種類，不記錄內容。</param>
    public ContentStore(string contentDirectory, ILogger<ContentStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentDirectory);
        ArgumentNullException.ThrowIfNull(logger);
        _root = Path.GetFullPath(contentDirectory);
        _temporaryDirectory = Path.Combine(_root, TemporaryDirectoryName);
        _logger = logger;
    }

    /// <summary>
    /// 把串流剩下的內容寫入內容檔案區：寫入唯一的暫存檔並同時計算雜湊，清空到磁碟後改名為目的檔名；
    /// 目的檔已經存在時刪除暫存檔。失敗或取消時不留下暫存檔。可以同時由多個執行緒呼叫。
    /// </summary>
    public Task<StoredContent> WriteAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return WriteCoreAsync(
            async (file, token) =>
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                try
                {
                    long length = 0;
                    int read;
                    while ((read = await content.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        hasher.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        length += read;
                    }

                    return new StoredContent(ContentHash.FromSha256(hasher.GetHashAndReset()), length);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            },
            cancellationToken);
    }

    /// <summary>把位元組寫入內容檔案區；寫入的方式與串流相同。</summary>
    public Task<StoredContent> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        WriteCoreAsync(
            async (file, token) =>
            {
                await file.WriteAsync(content, token).ConfigureAwait(false);
                return new StoredContent(ContentHash.FromSha256(SHA256.HashData(content.Span)), content.Length);
            },
            cancellationToken);

    /// <summary>
    /// 以唯讀、允許其他程式同時讀取的方式開啟內容檔案。
    /// 檔案不存在時傳回 <see langword="false"/>，呼叫端應視為尚未下載並修正參照。
    /// </summary>
    public bool TryOpenRead(ContentHash hash, [NotNullWhen(true)] out Stream? stream)
    {
        try
        {
            stream = new FileStream(PathOf(hash), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            stream = null;
            return false;
        }
    }

    /// <summary>
    /// 啟動後的清理：刪除暫存資料夾中的所有檔案；刪除在 <paramref name="startedAt"/> 之前建立、
    /// 而且沒有被任何來源參照的檔案；移除空的前置資料夾。刪除失敗的檔案略過，留到下次清理。
    /// </summary>
    /// <param name="sources">所有參照內容檔案的來源；在一個讀取交易中取它們的聯集。</param>
    /// <param name="reader">讀取參照的資料庫讀取者。</param>
    /// <param name="startedAt">本次啟動的時刻，以系統時鐘取得，與檔案系統記錄的建立時間比較。</param>
    /// <param name="cancellationToken">取消時停止，已刪除的不復原。</param>
    public async Task<ContentCleanupResult> CleanUpAsync(
        IEnumerable<IContentReferenceSource> sources,
        IStorageReader reader,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<IContentReferenceSource> sourceList = ValidateSources(sources);
        ArgumentNullException.ThrowIfNull(reader);

        var tally = new Tally();
        if (!Directory.Exists(_root))
        {
            return tally.ToResult();
        }

        DeleteTemporaryFiles(tally);

        HashSet<ContentHash> referenced = await ReadReferencesAsync(sourceList, reader, cancellationToken).ConfigureAwait(false);
        DateTime startedUtc = startedAt.UtcDateTime;
        foreach (DirectoryInfo directory in new DirectoryInfo(_root).EnumerateDirectories())
        {
            if (!IsPrefixDirectory(directory.Name))
            {
                continue;
            }

            foreach (FileInfo file in directory.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 不是這裡寫入的檔名不處理；檔名必須是雜湊，而且放在對應的前置資料夾中
                if (!ContentHash.TryParse(file.Name, out ContentHash hash) || !file.Name.StartsWith(directory.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!referenced.Contains(hash) && file.CreationTimeUtc < startedUtc)
                {
                    TryDeleteContent(hash, file.FullName, file.Length, tally);
                }
            }

            TryRemoveEmptyDirectory(directory.FullName);
        }

        ContentCleanupResult result = tally.ToResult();
        CleanupCompleted(_logger, result.DeletedFiles, result.FreedBytes, result.FailedDeletions);
        return result;
    }

    /// <summary>
    /// 回收之後刪除內容：在一個讀取交易中重新取得所有來源的參照，只刪除仍然沒有被任何來源參照的候選檔案。
    /// 不可回收的來源參照的檔案因此永遠不被刪除。呼叫端應在移除參照的交易提交之後呼叫。
    /// </summary>
    public async Task<ContentCleanupResult> DeleteUnreferencedAsync(
        IEnumerable<ContentHash> candidates,
        IEnumerable<IContentReferenceSource> sources,
        IStorageReader reader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        IReadOnlyList<IContentReferenceSource> sourceList = ValidateSources(sources);
        ArgumentNullException.ThrowIfNull(reader);

        var tally = new Tally();
        List<ContentHash> distinct = [.. candidates.Distinct()];
        if (distinct.Count == 0)
        {
            return tally.ToResult();
        }

        HashSet<ContentHash> referenced = await ReadReferencesAsync(sourceList, reader, cancellationToken).ConfigureAwait(false);
        foreach (ContentHash hash in distinct)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new FileInfo(PathOf(hash));
            if (!referenced.Contains(hash) && file.Exists)
            {
                TryDeleteContent(hash, file.FullName, file.Length, tally);
            }
        }

        ContentCleanupResult result = tally.ToResult();
        EvictionCompleted(_logger, result.DeletedFiles, distinct.Count, result.FreedBytes, result.FailedDeletions);
        return result;
    }

    private static IContentReferenceSource[] ValidateSources(IEnumerable<IContentReferenceSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        IContentReferenceSource[] list = [.. sources];

        // 沒有任何來源時所有檔案都像是沒有被參照；這只會是登錄遺漏，不能因此刪除全部內容
        if (list.Length == 0)
        {
            throw new ArgumentException("At least one content reference source is required.", nameof(sources));
        }

        return list;
    }

    private static bool IsPrefixDirectory(string name) => name.Length == 2 && !name.AsSpan().ContainsAnyExcept(ContentHash.HexDigits);

    private string PathOf(ContentHash hash) => Path.Combine(_root, hash.Value[..2], hash.Value);

    private async Task<StoredContent> WriteCoreAsync(Func<FileStream, CancellationToken, Task<StoredContent>> fill, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_temporaryDirectory);
        string temporary = Path.Combine(_temporaryDirectory, Guid.NewGuid().ToString("N"));

        // 寫入期間不允許其他程式開啟，清理也就無法刪除寫到一半的暫存檔
        FileStream? file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);
        try
        {
            StoredContent stored = await fill(file, cancellationToken).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
            Publish(ref file, temporary, stored.Hash);
            return stored;
        }
        catch
        {
            file?.Dispose();
            TryDeleteTemporary(temporary);
            throw;
        }
    }

    /// <summary>關閉暫存檔並放到目的位置；整段在鎖內，與刪除互斥。</summary>
    private void Publish(ref FileStream? file, string temporary, ContentHash hash)
    {
        string destination = PathOf(hash);
        lock (_gate)
        {
            file!.Dispose();
            file = null;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination))
            {
                // 相同內容只存一份；暫存檔刪除失敗時留給下次的清理，不影響這次寫入
                TryDeleteTemporary(temporary);
            }
            else
            {
                File.Move(temporary, destination);
            }

            _writtenThisRun.Add(hash.Prefix);
        }
    }

    private void DeleteTemporaryFiles(Tally tally)
    {
        if (!Directory.Exists(_temporaryDirectory))
        {
            return;
        }

        foreach (FileInfo file in new DirectoryInfo(_temporaryDirectory).EnumerateFiles())
        {
            lock (_gate)
            {
                // 寫入中的暫存檔不允許其他程式開啟，刪除會失敗；寫完的暫存檔在鎖內就已經改名，不會在這裡出現
                try
                {
                    long length = file.Length;
                    file.Delete();
                    tally.Deleted(length);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    tally.Failed();
                    LogTemporaryDeleteFailed(exception);
                }
            }
        }
    }

    private void TryDeleteContent(ContentHash hash, string path, long length, Tally tally)
    {
        lock (_gate)
        {
            if (_writtenThisRun.Contains(hash.Prefix))
            {
                return;
            }

            try
            {
                File.Delete(path);
                tally.Deleted(length);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                tally.Failed();
                LogContentDeleteFailed(hash, exception);
            }
        }
    }

    private void TryRemoveEmptyDirectory(string directory)
    {
        lock (_gate)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 資料夾正被使用或剛有檔案放入時保留，下次清理再處理
            }
        }
    }

    private void TryDeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogTemporaryDeleteFailed(exception);
        }
    }

    private async Task<HashSet<ContentHash>> ReadReferencesAsync(
        IReadOnlyList<IContentReferenceSource> sources,
        IStorageReader reader,
        CancellationToken cancellationToken)
    {
        (HashSet<ContentHash> referenced, int invalid) = await reader.ReadAsync(
            (connection, transaction) =>
            {
                HashSet<ContentHash> hashes = [];
                int invalidCount = 0;
                foreach (IContentReferenceSource source in sources)
                {
                    foreach (string value in source.ReadReferencedHashes(connection, transaction))
                    {
                        if (ContentHash.TryParse(value, out ContentHash hash))
                        {
                            hashes.Add(hash);
                        }
                        else
                        {
                            invalidCount++;
                        }
                    }
                }

                return (hashes, invalidCount);
            },
            cancellationToken).ConfigureAwait(false);

        if (invalid > 0)
        {
            InvalidReferences(_logger, invalid);
        }

        return referenced;
    }

    // 錯誤只記錄例外的種類：例外訊息含有完整路徑，也就是完整的雜湊
    private void LogContentDeleteFailed(ContentHash hash, Exception exception)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string hashPrefix = hash.ToShortString();
            string errorKind = exception.GetType().Name;
            ContentDeleteFailed(_logger, hashPrefix, errorKind);
        }
    }

    private void LogTemporaryDeleteFailed(Exception exception)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string errorKind = exception.GetType().Name;
            TemporaryDeleteFailed(_logger, errorKind);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Content cleanup deleted {DeletedFiles} file(s) freeing {FreedBytes} byte(s); {FailedDeletions} could not be deleted and are left for the next cleanup")]
    private static partial void CleanupCompleted(ILogger logger, int deletedFiles, long freedBytes, int failedDeletions);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {DeletedFiles} of {CandidateCount} evicted content file(s) freeing {FreedBytes} byte(s); {FailedDeletions} could not be deleted and are left for the next cleanup")]
    private static partial void EvictionCompleted(ILogger logger, int deletedFiles, int candidateCount, long freedBytes, int failedDeletions);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not delete content file {HashPrefix} ({ErrorKind}); it is left for the next cleanup")]
    private static partial void ContentDeleteFailed(ILogger logger, string hashPrefix, string errorKind);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not delete a temporary content file ({ErrorKind}); it is left for the next cleanup")]
    private static partial void TemporaryDeleteFailed(ILogger logger, string errorKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Content reference sources returned {InvalidCount} value(s) that are not content hashes; they were ignored")]
    private static partial void InvalidReferences(ILogger logger, int invalidCount);

    private sealed class Tally
    {
        private int _deleted;
        private long _freed;
        private int _failed;

        public void Deleted(long length)
        {
            _deleted++;
            _freed += length;
        }

        public void Failed() => _failed++;

        public ContentCleanupResult ToResult() => new(_deleted, _freed, _failed);
    }
}
