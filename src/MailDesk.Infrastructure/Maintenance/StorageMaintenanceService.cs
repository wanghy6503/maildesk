using Dapper;
using MailDesk.Core.Ai;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Maintenance;

/// <summary>
/// <see cref="IStorageMaintenance"/> 的實作：用量讀自資料庫的頁面統計與內容檔案區的列舉；清除以可回收的來源為範圍，
/// 移除參照的交易提交之後，經內容檔案區刪除仍然沒有被任何來源參照的檔案（不可回收的來源參照的檔案因此永遠不被刪除）。
/// </summary>
/// <remarks>
/// <para>
/// 清除已下載的郵件內容沿用快取回收的資料庫步驟，只是不限收信與抓取的時間：草稿與本機封存的郵件不在範圍內。
/// 內容被標回未下載的郵件之後開信時重新下載；同步時的預抓也可能在背景重新下載近期郵件的內文（預抓只挑選尚未下載的郵件；不在這裡觸發，
/// 還原後的暫停期間同步不執行，所以清除本身從不連線）。全文索引保留已經索引的內文。
/// </para>
/// <para>
/// 衍生內容的清除直接刪除 <c>derived_content</c> 的所有列：衍生內容快取的鍵完全取決於原文，下次開信時重新轉換並寫入。
/// AI 結果快取經由 AI 閘道既有的清除。
/// </para>
/// </remarks>
public sealed partial class StorageMaintenanceService : IStorageMaintenance
{
    /// <summary>清除已下載的郵件內容時一個交易處理的郵件數，與快取回收相同。</summary>
    public const int BatchSize = 50;

    private readonly string _databaseFile;
    private readonly string _contentDirectory;
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly MailStore _store;
    private readonly ContentStore _content;
    private readonly IContentReferenceSource[] _sources;
    private readonly IAiGateway? _ai;
    private readonly ILogger<StorageMaintenanceService> _logger;

    /// <param name="databaseFile">郵件資料庫的檔案；預寫日誌與共用記憶體檔在它旁邊。</param>
    /// <param name="contentDirectory">內容檔案區的根目錄。</param>
    /// <param name="reader">頁面統計與內容參照的讀取。</param>
    /// <param name="writer">移除參照的寫入。</param>
    /// <param name="store">郵件儲存：已下載內容的回收。</param>
    /// <param name="content">內容檔案區：刪除不再被參照的檔案。</param>
    /// <param name="sources">所有參照內容檔案的來源；至少一個。</param>
    /// <param name="ai">AI 閘道：清除結果快取；沒有時 AI 結果快取的清除不做任何事。</param>
    /// <param name="logger">日誌；只記錄數量與失敗的種類。</param>
    public StorageMaintenanceService(
        string databaseFile,
        string contentDirectory,
        IStorageReader reader,
        IStorageWriter writer,
        MailStore store,
        ContentStore content,
        IEnumerable<IContentReferenceSource> sources,
        IAiGateway? ai,
        ILogger<StorageMaintenanceService> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentDirectory);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(logger);
        _databaseFile = databaseFile;
        _contentDirectory = contentDirectory;
        _reader = reader;
        _writer = writer;
        _store = store;
        _content = content;
        _sources = [.. sources];
        if (_sources.Length == 0)
        {
            throw new ArgumentException("At least one content reference source is required.", nameof(sources));
        }

        _ai = ai;
        _logger = logger;
    }

    private enum ContentCategory
    {
        Unreferenced,
        Derived,
        Mail,
        User,
    }

    public Task<StorageUsage> MeasureAsync(CancellationToken cancellationToken) =>
        // 列舉檔案與頁面統計都是同步的 I/O，不佔用呼叫端（介面）的執行緒
        Task.Run(() => MeasureCoreAsync(cancellationToken), cancellationToken);

    public Task<CacheClearResult> ClearAsync(CacheKind kind, CancellationToken cancellationToken) => kind switch
    {
        CacheKind.DerivedContent => Task.Run(() => ClearDerivedContentAsync(cancellationToken), cancellationToken),
        CacheKind.AiResults => ClearAiResultsAsync(cancellationToken),
        CacheKind.DownloadedMail => Task.Run(() => ClearDownloadedMailAsync(cancellationToken), cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>一個來源參照的檔案的類別：不可回收的是使用者資料；目前可回收的來源只有郵件內容與衍生內容，之後新增的可回收來源視為衍生內容（重新產生即可）。</summary>
    private static ContentCategory Classify(IContentReferenceSource source) => source switch
    {
        { IsEvictable: false } => ContentCategory.User,
        MessagePartContentSource or RawMessageContentSource => ContentCategory.Mail,
        _ => ContentCategory.Derived,
    };

    private static long FileLength(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : 0;
    }

    private static bool IsPrefixDirectory(string name) => name.Length == 2 && !name.AsSpan().ContainsAnyExcept(ContentHash.HexDigits);

    /// <summary>名稱以 <paramref name="prefix"/> 開頭的資料表與索引在資料庫中佔用的位元組；沒有頁面統計時為 <see langword="null"/>。</summary>
    private static long? PageBytes(SqliteConnection connection, SqliteTransaction transaction, string prefix)
    {
        try
        {
            List<string> names = connection.Query<string>(
                "SELECT name FROM sqlite_schema WHERE type IN ('table', 'index') AND substr(name, 1, length(@prefix)) = @prefix",
                new { prefix },
                transaction).AsList();
            long total = 0;
            foreach (string name in names)
            {
                // 名稱以等號限定時頁面統計只走那一棵樹，不必掃描整個資料庫
                total += connection.ExecuteScalar<long?>("SELECT sum(pgsize) FROM dbstat WHERE name = @name", new { name }, transaction) ?? 0;
            }

            return total;
        }
        catch (SqliteException)
        {
            // 這個 SQLite 沒有編入頁面統計的虛擬表
            return null;
        }
    }

    /// <summary>
    /// 沒有頁面統計時全文索引的估計：每個全文索引表的影子資料表中儲存的位元組（索引的資料區塊、每封郵件的大小紀錄與詞的目錄），
    /// 加上每封郵件的索引狀態。不含頁面的額外空間，所以略小於實際佔用；讀不到時為 <see langword="null"/>。
    /// </summary>
    private static long? SearchIndexDataBytes(SqliteConnection connection, SqliteTransaction transaction)
    {
        try
        {
            List<string> indexes = connection.Query<string>(
                "SELECT name FROM sqlite_schema WHERE type = 'table' AND substr(name, 1, 7) = 'search_' AND sql LIKE 'CREATE VIRTUAL TABLE%'",
                transaction: transaction).AsList();
            long total = connection.ExecuteScalar<long>("SELECT count(*) * 16 FROM search_document", transaction: transaction);
            foreach (string index in indexes)
            {
                // 名稱取自資料庫自己的結構描述，不是外部輸入；仍以雙引號包住
                string quoted = "\"" + index.Replace("\"", "\"\"", StringComparison.Ordinal);
                total += connection.ExecuteScalar<long>($"SELECT coalesce(sum(length(block)), 0) FROM {quoted}_data\"", transaction: transaction);
                total += connection.ExecuteScalar<long>($"SELECT coalesce(sum(length(sz)), 0) FROM {quoted}_docsize\"", transaction: transaction);
                total += connection.ExecuteScalar<long>($"SELECT coalesce(sum(length(term) + 16), 0) FROM {quoted}_idx\"", transaction: transaction);
            }

            return total;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private async Task<StorageUsage> MeasureCoreAsync(CancellationToken cancellationToken)
    {
        long databaseBytes = FileLength(_databaseFile) + FileLength(_databaseFile + "-wal") + FileLength(_databaseFile + "-shm");
        (long? searchBytes, long aiBytes, Dictionary<ContentHash, ContentCategory> categories) = await _reader.ReadAsync(
            (connection, transaction) =>
            {
                long? search = PageBytes(connection, transaction, "search_") ?? SearchIndexDataBytes(connection, transaction);
                long ai = PageBytes(connection, transaction, "ai_result")
                    ?? connection.ExecuteScalar<long>("SELECT coalesce(sum(length(CAST(text AS BLOB))), 0) FROM ai_result", transaction: transaction);
                return (search, ai, ReadCategories(connection, transaction));
            },
            cancellationToken).ConfigureAwait(false);

        var tally = new Dictionary<ContentCategory, ContentUsage>();
        if (Directory.Exists(_contentDirectory))
        {
            foreach (DirectoryInfo directory in new DirectoryInfo(_contentDirectory).EnumerateDirectories())
            {
                if (!IsPrefixDirectory(directory.Name))
                {
                    continue;
                }

                foreach (FileInfo file in directory.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ContentHash.TryParse(file.Name, out ContentHash hash) || !file.Name.StartsWith(directory.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ContentCategory category = categories.GetValueOrDefault(hash, ContentCategory.Unreferenced);
                    ContentUsage current = tally.GetValueOrDefault(category);
                    tally[category] = new ContentUsage(current.Files + 1, current.Bytes + file.Length);
                }
            }
        }

        var usage = new StorageUsage(
            databaseBytes,
            searchBytes,
            aiBytes,
            tally.GetValueOrDefault(ContentCategory.Mail),
            tally.GetValueOrDefault(ContentCategory.Derived),
            tally.GetValueOrDefault(ContentCategory.User),
            tally.GetValueOrDefault(ContentCategory.Unreferenced));
        UsageMeasured(_logger, usage.DatabaseBytes, usage.ContentTotal.Files, usage.ContentTotal.Bytes, searchBytes is not null);
        return usage;
    }

    /// <summary>每個被參照的雜湊的類別；被多個來源參照時取優先的（使用者資料、郵件內容、衍生內容）。</summary>
    private Dictionary<ContentHash, ContentCategory> ReadCategories(SqliteConnection connection, SqliteTransaction transaction)
    {
        var categories = new Dictionary<ContentHash, ContentCategory>();
        foreach (IContentReferenceSource source in _sources)
        {
            ContentCategory category = Classify(source);
            foreach (string value in source.ReadReferencedHashes(connection, transaction))
            {
                if (ContentHash.TryParse(value, out ContentHash hash) && (!categories.TryGetValue(hash, out ContentCategory existing) || existing < category))
                {
                    categories[hash] = category;
                }
            }
        }

        return categories;
    }

    private async Task<CacheClearResult> ClearDerivedContentAsync(CancellationToken cancellationToken)
    {
        (int removed, List<string> hashes) = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                List<string> referenced = transaction.Connection.Query<string>("SELECT DISTINCT content_hash FROM derived_content", transaction: transaction.Transaction).AsList();
                int rows = transaction.Connection.Execute("DELETE FROM derived_content", transaction: transaction.Transaction);
                return (rows, referenced);
            },
            cancellationToken).ConfigureAwait(false);
        ContentCleanupResult deleted = await DeleteAsync(hashes, cancellationToken).ConfigureAwait(false);
        var result = new CacheClearResult(removed, deleted.DeletedFiles, deleted.FreedBytes);
        Cleared(_logger, CacheKind.DerivedContent, result.RemovedEntries, result.DeletedFiles, result.FreedBytes);
        return result;
    }

    private async Task<CacheClearResult> ClearAiResultsAsync(CancellationToken cancellationToken)
    {
        int removed = _ai is null ? 0 : await _ai.ClearCacheAsync(cancellationToken).ConfigureAwait(false);
        var result = new CacheClearResult(removed, 0, 0);
        Cleared(_logger, CacheKind.AiResults, result.RemovedEntries, 0, 0);
        return result;
    }

    private async Task<CacheClearResult> ClearDownloadedMailAsync(CancellationToken cancellationToken)
    {
        int evicted = 0;
        int deletedFiles = 0;
        long freed = 0;
        while (true)
        {
            // 不限收信與抓取的時間：所有可回收的郵件內容；草稿與本機封存的郵件由回收的條件排除
            ContentRelease release = await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => _store.EvictContent(transaction, DateTimeOffset.MaxValue, DateTimeOffset.MaxValue, BatchSize),
                cancellationToken).ConfigureAwait(false);
            evicted += release.MessageCount;
            ContentCleanupResult deleted = await DeleteAsync(release.UnreferencedHashes, cancellationToken).ConfigureAwait(false);
            deletedFiles += deleted.DeletedFiles;
            freed += deleted.FreedBytes;
            if (release.MessageCount < BatchSize)
            {
                break;
            }
        }

        var result = new CacheClearResult(evicted, deletedFiles, freed);
        Cleared(_logger, CacheKind.DownloadedMail, result.RemovedEntries, result.DeletedFiles, result.FreedBytes);
        return result;
    }

    private async Task<ContentCleanupResult> DeleteAsync(IReadOnlyCollection<string> hashes, CancellationToken cancellationToken) =>
        hashes.Count == 0
            ? default
            : await _content.DeleteUnreferencedAsync(hashes.Select(ContentHash.Parse), _sources, _reader, cancellationToken).ConfigureAwait(false);

    [LoggerMessage(Level = LogLevel.Information, Message = "Storage usage measured: database {DatabaseBytes} byte(s), {ContentFiles} content file(s) of {ContentBytes} byte(s); search index measured {SearchIndexMeasured}")]
    private static partial void UsageMeasured(ILogger logger, long databaseBytes, int contentFiles, long contentBytes, bool searchIndexMeasured);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleared {Kind}: {Removed} entr(ies), {DeletedFiles} content file(s), {FreedBytes} byte(s) freed")]
    private static partial void Cleared(ILogger logger, CacheKind kind, int removed, int deletedFiles, long freedBytes);
}
